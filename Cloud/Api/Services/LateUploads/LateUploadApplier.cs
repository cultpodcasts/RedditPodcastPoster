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

public interface ILateUploadApplier
{
    /// <summary>
    /// Writes the hold's <see cref="LateUploadHold.Decision"/> to the catalogue. Returns why it cannot be applied, with
    /// nothing written, or null once applied. Applying the same decision again writes nothing new.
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
        if (decision.Choice == LateUploadChoice.DoNotAdd)
        {
            return null;
        }

        var podcast = await podcastRepository.GetPodcast(hold.PodcastId);
        if (podcast == null)
        {
            return "The podcast no longer exists.";
        }

        var upload = hold.Upload;
        upload.Id = hold.Id;
        var targetId = decision.Choice == LateUploadChoice.SameEpisode ? decision.EpisodeId!.Value : hold.Id;
        var stored = await episodeRepository.GetByPodcastId(podcast.Id).ToListAsync(cancellationToken);

        // Someone may have added the upload by hand while it waited.
        var holder = stored.FirstOrDefault(x => x.Id != targetId && SharesAPlatformId(x, upload));
        if (holder != null)
        {
            return $"The upload is already on the episode '{holder.Title}' ({holder.Id}).";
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
            await episodeRepository.Save(target);
            episode = target;
        }
        else
        {
            episode = target ?? await Add(podcast, upload);
        }

        await UpdateLatestReleased(podcast, episode);
        await Index(podcast, episode, cancellationToken);
        if (decision.Choice == LateUploadChoice.NewEpisode &&
            HeroAutoPromoteSelector.GetSkipReason(podcast, episode, timeProvider.GetUtcNow().UtcDateTime) ==
            HeroAutoPromoteSkipReason.None)
        {
            await heroEpisodePromoter.PromoteAsync([episode.Id], cancellationToken);
        }

        return null;
    }

    private async Task<Episode> Add(Podcast podcast, Episode upload)
    {
        upload.SetPodcastProperties(podcast);
        CatalogueCreated.Stamp(upload, timeProvider.GetUtcNow().UtcDateTime);
        if (!upload.Removed)
        {
            await subjectEnricher.EnrichSubjects(
                upload, await subjectEnrichmentOptionsFactory.CreateAsync(podcast, upload));
            await guestEnricher.EnrichGuests(upload);
        }

        await episodeRepository.Save(upload);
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
