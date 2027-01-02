using Microsoft.Extensions.Logging;
using RedditPodcastPoster.EntitySearchIndexer.Services;
using RedditPodcastPoster.Episodes.Merging;
using RedditPodcastPoster.Models.Catalogue;
using RedditPodcastPoster.Models.Episodes;
using RedditPodcastPoster.Models.LateUploads;
using RedditPodcastPoster.Models.Podcasts;
using RedditPodcastPoster.People.Enrichers;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using RedditPodcastPoster.PodcastServices.Abstractions.Heroes;
using RedditPodcastPoster.Subjects.Enrichers;
using RedditPodcastPoster.Subjects.Factories;
using RedditPodcastPoster.UrlSubmission.Services;

namespace Api.Services.LateUploads;

/// <summary>
/// An apply that failed after a catalogue write may have happened, so the hold must not be reopened.
/// </summary>
public sealed class LateUploadWriteException(Exception inner)
    : Exception("The apply failed after a catalogue write may have happened.", inner);

public interface ILateUploadApplier
{
    /// <summary>
    /// Writes the hold's <see cref="LateUploadHold.Decision"/> to the catalogue. Returns why it cannot be applied, with
    /// nothing written by this call, or null once applied. Applying the same decision again adds nothing new. A failure
    /// from the first write on is a <see cref="LateUploadWriteException"/>; any other exception wrote nothing.
    /// </summary>
    Task<string?> ApplyAsync(LateUploadHold hold, CancellationToken cancellationToken);
}

public class LateUploadApplier(
    IPodcastRepository podcastRepository,
    IEpisodeRepository episodeRepository,
    IEpisodePlatformMerger platformMerger,
    ICatalogueOwnershipGuard ownershipGuard,
    ISubjectEnricher subjectEnricher,
    ISubjectEnrichmentOptionsFactory subjectEnrichmentOptionsFactory,
    IEpisodeGuestEnricher guestEnricher,
    IEpisodeSearchIndexerService searchIndexer,
    IHeroEpisodePromoter heroEpisodePromoter,
    TimeProvider timeProvider,
    ILogger<LateUploadApplier> logger) : ILateUploadApplier
{
    public async Task<string?> ApplyAsync(LateUploadHold hold, CancellationToken cancellationToken)
    {
        var decision = hold.Decision ?? throw new InvalidOperationException($"Hold '{hold.Id}' has no decision.");
        var podcast = await podcastRepository.GetPodcast(hold.PodcastId);
        if (podcast == null)
        {
            return decision.Choice == LateUploadChoice.DoNotAdd ? null : "The podcast no longer exists.";
        }

        var upload = hold.Upload;
        upload.Id = hold.Id;
        var targetId = decision.Choice == LateUploadChoice.SameEpisode ? decision.EpisodeId!.Value : hold.Id;
        var stored = await episodeRepository.GetByPodcastId(podcast.Id).ToListAsync(cancellationToken);

        if (decision.Choice == LateUploadChoice.DoNotAdd)
        {
            // An interrupted apply, or someone by hand, may already have put it in the catalogue.
            var added = stored.FirstOrDefault(x => x.Id == hold.Id || SharesAPlatformId(x, upload));
            return added == null ? null : AlreadyOn(added);
        }

        // Someone may have added the upload by hand while it waited.
        var holder = stored.FirstOrDefault(x => x.Id != targetId && SharesAPlatformId(x, upload));
        if (holder != null)
        {
            return AlreadyOn(holder);
        }

        foreach (var key in new[] { ServiceKeys.YouTube, ServiceKeys.Spotify, ServiceKeys.Apple })
        {
            var url = EpisodeServicePresence.TryGetUrl(upload, key);
            if (url != null && await ownershipGuard.FindOwner(url, cancellationToken) is not null)
            {
                return "The upload is already a film, TV episode or news report.";
            }
        }

        var target = stored.FirstOrDefault(x => x.Id == targetId);
        Episode episode;
        if (decision.Choice == LateUploadChoice.SameEpisode)
        {
            if (target == null)
            {
                return "The chosen episode no longer exists.";
            }

            if (HasAnotherPlatformId(target, upload))
            {
                return "The chosen episode already has a different link for this service.";
            }

            platformMerger.MergeInPlace(target, upload, podcast);
            episode = target;
        }
        else
        {
            episode = target ?? await Prepare(podcast, upload);
        }

        try
        {
            if (decision.Choice == LateUploadChoice.NewEpisode && target != null)
            {
                // An earlier apply stored the episode and may have failed before the podcast was moved forward.
                await UpdateLatestReleased(podcast, episode);
            }
            else
            {
                // Saving an episode also moves the podcast's latest release forward.
                await episodeRepository.Save(episode);
            }

            await Index(podcast, episode, cancellationToken);
            if (decision.Choice == LateUploadChoice.NewEpisode &&
                HeroAutoPromoteSelector.GetSkipReason(podcast, episode, timeProvider.GetUtcNow().UtcDateTime) ==
                HeroAutoPromoteSkipReason.None)
            {
                await heroEpisodePromoter.PromoteAsync([episode.Id], cancellationToken);
            }
        }
        catch (Exception ex)
        {
            throw new LateUploadWriteException(ex);
        }

        return null;
    }

    private static string AlreadyOn(Episode holder) =>
        $"The upload is already on the episode '{holder.Title}' ({holder.Id}).";

    private async Task<Episode> Prepare(Podcast podcast, Episode upload)
    {
        upload.SetPodcastProperties(podcast);
        CatalogueCreated.Stamp(upload, timeProvider.GetUtcNow().UtcDateTime);
        if (!upload.Removed)
        {
            await subjectEnricher.EnrichSubjects(
                upload, await subjectEnrichmentOptionsFactory.CreateAsync(podcast, upload));
            await guestEnricher.EnrichGuests(upload);
        }

        return upload;
    }

    private async Task UpdateLatestReleased(Podcast podcast, Episode episode)
    {
        if (podcast.LatestReleased == null || episode.ReleaseUtc > podcast.LatestReleased)
        {
            podcast.LatestReleased = episode.ReleaseUtc;
            await podcastRepository.Save(podcast);
        }
    }

    /// <summary>The catalogue write has happened, so a search failure is logged and does not undo the decision.</summary>
    private async Task Index(Podcast podcast, Episode episode, CancellationToken cancellationToken)
    {
        try
        {
            await searchIndexer.IndexEpisode(podcast, episode, cancellationToken);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failure indexing episode '{EpisodeId}' after a late-upload decision.", episode.Id);
        }
    }

    private static bool SharesAPlatformId(Episode stored, Episode upload) =>
        PlatformIds(stored).Zip(PlatformIds(upload)).Any(x => x.First != null && x.First == x.Second);

    private static bool HasAnotherPlatformId(Episode stored, Episode upload) =>
        PlatformIds(stored).Zip(PlatformIds(upload))
            .Any(x => x.First != null && x.Second != null && x.First != x.Second);

    private static string?[] PlatformIds(Episode episode) =>
    [
        EpisodeServicePresence.YouTubeEpisodeId(episode),
        EpisodeServicePresence.SpotifyEpisodeId(episode),
        EpisodeServicePresence.AppleEpisodeId(episode)?.ToString()
    ];
}
