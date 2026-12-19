using System.Text.Json;
using Api.Models;
using Api.Services.Catalogue;
using RedditPodcastPoster.Models.Social;
using Azure.Search.Documents;
using Microsoft.Extensions.Logging;
using DomainPodcast = RedditPodcastPoster.Models.Podcasts.Podcast;
using RedditPodcastPoster.EntitySearchIndexer.D1Search;
using RedditPodcastPoster.EntitySearchIndexer.Services;
using RedditPodcastPoster.Models.Cosmos;
using RedditPodcastPoster.Models.Episodes;
using RedditPodcastPoster.Models.Podcasts;
using RedditPodcastPoster.Persistence.Abstractions.FileKeys;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using RedditPodcastPoster.PodcastServices.Abstractions.Models;
using RedditPodcastPoster.UrlShortening.Services;
using Api.Services.YouTube;

namespace Api.Services.Podcasts;

public class PodcastUpdateService(
    IPodcastRepository podcastRepository,
    IEpisodeRepository episodeRepository,
    IEpisodeSearchIndexerService searchIndexerService,
    SearchClient searchClient,
    ID1SearchSyncClient d1SearchSync,
    IShortnerService shortnerService,
    PodcastChangeApplier podcastChangeApplier,
    PodcastEpisodeProjectionHelper episodeProjectionHelper,
    IFileKeyAllocator fileKeyAllocator,
    IYouTubePlaylistGuard youTubePlaylistGuard,
    IChannelWideYouTubeClaimGuard channelWideYouTubeClaimGuard,
    ILogger<PodcastUpdateService> logger) : IPodcastUpdateService
{
    /// <summary>Episodes re-indexed per call after a restore or a projection change (#1894).</summary>
    internal const int ReindexBatchSize = 100;

    public async Task<PodcastUpdateResult> UpdateAsync(
        PodcastChangeRequestWrapper podcastChangeRequestWrapper,
        CancellationToken c)
    {
        try
        {
            logger.LogInformation(
                "{method}: Podcast Change Request: episode-id: '{podcastId}'. {podcastChangeRequestWrapper}",
                nameof(UpdateAsync), podcastChangeRequestWrapper.PodcastId,
                JsonSerializer.Serialize(podcastChangeRequestWrapper.Podcast));
            if (!DescriptionRegexTokens.TryValidate(podcastChangeRequestWrapper.Podcast.DescriptionRegex,
                    out var descriptionRegexError))
            {
                // Tokens such as {episode-title} are expanded with sample values before validating.
                logger.LogWarning(
                    "{method}: Invalid description-regex for podcast-id '{podcastId}': {error}",
                    nameof(UpdateAsync), podcastChangeRequestWrapper.PodcastId, descriptionRegexError);
                return new PodcastUpdateResult(
                    PodcastUpdateStatus.BadRequest,
                    podcastChangeRequestWrapper.PodcastId,
                    Error: $"Invalid description-regex: {descriptionRegexError}");
            }

            if (!EpisodeMatchRegexes.TryValidate(podcastChangeRequestWrapper.Podcast.EpisodeMatchRegex,
                    out var episodeMatchRegexError))
            {
                // Enrichment and merging pair episodes on its episodematch/title group, so a pattern with neither does nothing (#1675).
                logger.LogWarning(
                    "{method}: Invalid episode-match-regex for podcast-id '{podcastId}': {error}",
                    nameof(UpdateAsync), podcastChangeRequestWrapper.PodcastId, episodeMatchRegexError);
                return new PodcastUpdateResult(
                    PodcastUpdateStatus.BadRequest,
                    podcastChangeRequestWrapper.PodcastId,
                    Error: $"Invalid episode-match-regex: {episodeMatchRegexError}");
            }

            if (SocialHandle.ValidateHandles(
                    podcastChangeRequestWrapper.Podcast.TwitterHandle,
                    podcastChangeRequestWrapper.Podcast.BlueskyHandle) is { } handleError)
            {
                logger.LogWarning("{method}: Invalid social handle for podcast-id '{podcastId}': {error}",
                    nameof(UpdateAsync), podcastChangeRequestWrapper.PodcastId, handleError);
                return new PodcastUpdateResult(
                    PodcastUpdateStatus.BadRequest,
                    podcastChangeRequestWrapper.PodcastId,
                    Error: handleError);
            }

            var podcast = await podcastRepository.GetBy(x => x.Id == podcastChangeRequestWrapper.PodcastId);
            if (podcast == null)
            {
                logger.LogWarning("{method}: Podcast with id '{podcastId}' not found.", nameof(UpdateAsync),
                    podcastChangeRequestWrapper.PodcastId);
                return new PodcastUpdateResult(PodcastUpdateStatus.NotFound, podcastChangeRequestWrapper.PodcastId);
            }

            logger.LogInformation("{method}: Updating podcast-id '{podcastId}'.", nameof(UpdateAsync),
                podcastChangeRequestWrapper.PodcastId);

            var playlistCheck = await youTubePlaylistGuard.Check(
                podcast.YouTubePlaylistId,
                podcastChangeRequestWrapper.Podcast.YouTubePlaylistId,
                podcast.YouTubePlaylistOwnerChannelId,
                c);
            if (playlistCheck is { IsAllowed: false } refusedPlaylist)
            {
                logger.LogWarning("{method}: podcast-id '{podcastId}' refused: {code}. {message}", nameof(UpdateAsync),
                    podcastChangeRequestWrapper.PodcastId, refusedPlaylist.Code, refusedPlaylist.Message);
                return new PodcastUpdateResult(
                    refusedPlaylist.IsRetryable ? PodcastUpdateStatus.ServiceUnavailable : PodcastUpdateStatus.BadRequest,
                    podcastChangeRequestWrapper.PodcastId,
                    Error: refusedPlaylist.Message,
                    Code: refusedPlaylist.Code);
            }

            if (await youTubePlaylistGuard.CheckChannelAgainstPlaylist(
                    podcast.YouTubePlaylistId,
                    podcastChangeRequestWrapper.Podcast.YouTubePlaylistId,
                    podcast.YouTubeChannelId,
                    podcastChangeRequestWrapper.Podcast.YouTubeChannelId,
                    c) is { } refusedChannel)
            {
                logger.LogWarning("{method}: podcast-id '{podcastId}' refused: {code}. {message}", nameof(UpdateAsync),
                    podcastChangeRequestWrapper.PodcastId, refusedChannel.Code, refusedChannel.Message);
                return new PodcastUpdateResult(
                    refusedChannel.IsRetryable ? PodcastUpdateStatus.ServiceUnavailable : PodcastUpdateStatus.BadRequest,
                    podcastChangeRequestWrapper.PodcastId,
                    Error: refusedChannel.Message,
                    Code: refusedChannel.Code);
            }

            if (PodcastAdditionalYouTubeChannels.Check(podcast, podcastChangeRequestWrapper.Podcast) is
                { } additionalRefused)
            {
                logger.LogWarning("{method}: podcast-id '{podcastId}' refused: {code}. {message}", nameof(UpdateAsync),
                    podcastChangeRequestWrapper.PodcastId, additionalRefused.Code, additionalRefused.Message);
                return new PodcastUpdateResult(
                    PodcastUpdateStatus.BadRequest,
                    podcastChangeRequestWrapper.PodcastId,
                    Error: additionalRefused.Message,
                    Code: additionalRefused.Code);
            }

            if (await PodcastAdditionalYouTubeChannels.CheckPlaylists(
                    podcast, podcastChangeRequestWrapper.Podcast, youTubePlaylistGuard, c) is
                { } additionalPlaylistRefused)
            {
                logger.LogWarning("{method}: podcast-id '{podcastId}' refused: {code}. {message}", nameof(UpdateAsync),
                    podcastChangeRequestWrapper.PodcastId, additionalPlaylistRefused.Code,
                    additionalPlaylistRefused.Message);
                return new PodcastUpdateResult(
                    additionalPlaylistRefused.IsRetryable
                        ? PodcastUpdateStatus.ServiceUnavailable
                        : PodcastUpdateStatus.BadRequest,
                    podcastChangeRequestWrapper.PodcastId,
                    Error: additionalPlaylistRefused.Message,
                    Code: additionalPlaylistRefused.Code);
            }

            if (ChannelWideYouTubeClaimProjection.ChangeAffectsClaim(podcastChangeRequestWrapper.Podcast))
            {
                var (projectedChannel, projectedPlaylist, projectedRemoved) =
                    ChannelWideYouTubeClaimProjection.ForPodcast(podcast, podcastChangeRequestWrapper.Podcast);
                if (await channelWideYouTubeClaimGuard.Check(
                        podcast.Id,
                        ChannelWideYouTubeClaimKind.Podcast,
                        projectedChannel,
                        projectedPlaylist,
                        projectedRemoved,
                        c) is { } claimConflict)
                {
                    logger.LogWarning("{method}: podcast-id '{podcastId}' refused: {code}. {message}", nameof(UpdateAsync),
                        podcastChangeRequestWrapper.PodcastId, ChannelWideYouTubeClaimConflict.Code, claimConflict.Message);
                    return new PodcastUpdateResult(
                        PodcastUpdateStatus.BadRequest,
                        podcastChangeRequestWrapper.PodcastId,
                        Error: claimConflict.Message,
                        Code: ChannelWideYouTubeClaimConflict.Code);
                }
            }

            if (PodcastAdditionalYouTubeChannels.ListRequested(podcastChangeRequestWrapper.Podcast) ||
                podcastChangeRequestWrapper.Podcast.Removed != null)
            {
                var projectedRemoved = podcastChangeRequestWrapper.Podcast.Removed ?? podcast.IsRemoved();
                foreach (var additionalChannel in PodcastAdditionalYouTubeChannels.Projected(
                             podcast, podcastChangeRequestWrapper.Podcast))
                {
                    if (await channelWideYouTubeClaimGuard.Check(
                            podcast.Id,
                            ChannelWideYouTubeClaimKind.Podcast,
                            additionalChannel.YouTubeChannelId,
                            additionalChannel.YouTubePlaylistId,
                            projectedRemoved,
                            c) is { } additionalConflict)
                    {
                        logger.LogWarning("{method}: podcast-id '{podcastId}' refused: {code}. {message}",
                            nameof(UpdateAsync), podcastChangeRequestWrapper.PodcastId,
                            ChannelWideYouTubeClaimConflict.Code, additionalConflict.Message);
                        return new PodcastUpdateResult(
                            PodcastUpdateStatus.BadRequest,
                            podcastChangeRequestWrapper.PodcastId,
                            Error: additionalConflict.Message,
                            Code: ChannelWideYouTubeClaimConflict.Code);
                    }
                }
            }

            var previousPodcastLanguage = podcast.Language;
            var wasRemoved = podcast.Removed == true;
            podcastChangeApplier.Apply(podcast, podcastChangeRequestWrapper.Podcast);
            if (YouTubePlaylistOwnerChannel.DerivedOwnerIfChannelBlank(playlistCheck, podcast.YouTubeChannelId) is
                { } derivedOwner)
            {
                podcast.YouTubeChannelId = derivedOwner;
            }

            YouTubePlaylistOwnerChannel.PersistFromCheck(
                podcast.YouTubePlaylistId,
                playlistCheck,
                () => podcast.YouTubePlaylistOwnerChannelId = null,
                owner => podcast.YouTubePlaylistOwnerChannelId = owner);
            var nameChanged = false;
            if (podcastChangeRequestWrapper.AllowNameChange &&
                !string.IsNullOrWhiteSpace(podcastChangeRequestWrapper.Podcast.Name))
            {
                await UpdateName(podcast, podcastChangeRequestWrapper.Podcast.Name);
                nameChanged = true;
            }

            await podcastRepository.Save(podcast);

            if (podcastChangeRequestWrapper.Podcast.Language != null)
            {
                await PropagatePodcastLanguageToEpisodes(podcast, previousPodcastLanguage, c);
            }

            // Name, search terms, and removed (set or clear) all affect denormalised episode projections (#1621).
            // Language propagation already runs SetPodcastProperties on each episode — skip a second Cosmos walk.
            var languagePropagated = podcastChangeRequestWrapper.Podcast.Language != null;
            if ((nameChanged || podcastChangeRequestWrapper.Podcast.ChangesEpisodePodcastProjection)
                && !languagePropagated)
            {
                await episodeProjectionHelper.HydrateDetachedEpisodePodcastProjection(podcast, c);
            }

            var restored = wasRemoved && podcastChangeRequestWrapper.Podcast.Removed == false;
            var failureDeletingFromIndex = false;
            var failureIndexingEpisodes = false;
            if (podcastChangeRequestWrapper.Podcast.Removed.HasValue &&
                podcastChangeRequestWrapper.Podcast.Removed.Value)
            {
                failureDeletingFromIndex = !await DeleteEpisodesFromSearchIndex(c, podcast);
                await DeleteEpisodesFromShortner(podcast, c);
            }
            else if (restored
                     || ((nameChanged || podcastChangeRequestWrapper.Podcast.SearchTerms != null)
                         && !languagePropagated))
            {
                // Search-terms (and rename) push-index immediately — same as language / rename parity (#1621).
                // A restore (removed true to false) re-indexes too: removal deleted the episodes from Azure and D1
                // (#1894), and IndexEpisodes upserts eligible ones to both, so they are back at once instead of
                // waiting for the pull indexer (Azure) and the next hourly D1 drip.
                // Language propagation already IndexEpisodes for episodes it saved.
                var episodeIds = await episodeProjectionHelper.GetEpisodeIdsByPodcastId(podcast.Id, c);
                if (episodeIds.Count > 0)
                {
                    try
                    {
                        // Bounded batches: a podcast can have thousands of episodes.
                        foreach (var batch in episodeIds.Chunk(ReindexBatchSize))
                        {
                            await searchIndexerService.IndexEpisodes(batch, c);
                        }
                    }
                    catch (Exception ex)
                    {
                        logger.LogError(ex,
                            "{method}: Failed to re-index episodes after podcast projection change for podcast-id '{podcastId}'.",
                            nameof(UpdateAsync), podcastChangeRequestWrapper.PodcastId);
                        failureIndexingEpisodes = true;
                    }
                }
            }

            return new PodcastUpdateResult(
                PodcastUpdateStatus.Accepted,
                FailureIndexingEpisodes: failureIndexingEpisodes,
                FailureDeletingFromIndex: failureDeletingFromIndex);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "{method}: Failed to update podcast.", nameof(UpdateAsync));
            return new PodcastUpdateResult(PodcastUpdateStatus.Failed);
        }
    }

    private async Task PropagatePodcastLanguageToEpisodes(
        DomainPodcast podcast,
        string? previousPodcastLanguage,
        CancellationToken c)
    {
        // Move episodes that still follow the previous podcast default onto the new default.
        // Null episode language is English (not "unset"): do not stamp a non-English default onto
        // English overrides. See docs/episode-language.md.
        var updatedEpisodeIds = new List<Guid>();
        await foreach (var episode in episodeRepository.GetByPodcastId(podcast.Id).WithCancellation(c))
        {
            var (projectionUpdated, _) = episode.SetPodcastProperties(podcast, inheritLanguageIfUnset: false);
            var languageUpdated = episode.ApplyPodcastDefaultLanguageChange(
                previousPodcastLanguage,
                podcast.Language);
            if (!projectionUpdated && !languageUpdated)
            {
                continue;
            }

            await episodeRepository.Save(episode);
            updatedEpisodeIds.Add(episode.Id);
        }

        if (updatedEpisodeIds.Count == 0)
        {
            return;
        }

        try
        {
            await searchIndexerService.IndexEpisodes(updatedEpisodeIds, c);
        }
        catch (Exception ex)
        {
            logger.LogError(ex,
                "{method}: Failed to re-index episodes after language propagation for podcast-id '{podcastId}'.",
                nameof(PropagatePodcastLanguageToEpisodes), podcast.Id);
        }
    }

    private async Task UpdateName(DomainPodcast podcast, string? podcastName)
    {
        if (string.IsNullOrWhiteSpace(podcastName))
        {
            throw new InvalidOperationException("Supplied podcast-name is null/empty");
        }

        var sameNamePodcasts =
            await podcastRepository.GetAllBy(x => x.Name == podcastName && x.Id != podcast.Id)
                .ToListAsync();
        if (sameNamePodcasts.Count > 0)
        {
            throw new InvalidOperationException(
                $"Other podcasts have requested name '{podcastName}'. Podcast-ids: {string.Join(", ", sameNamePodcasts.Select(x => $"'{x.Id}'"))}.");
        }

        podcast.Name = podcastName.Trim();
        // An edit with a name change re-keys the podcast, as it always has, but the key is never empty and never
        // another podcast's: a name with no usable Latin slug keeps a usable current key (else gets an id key).
        podcast.FileKey = await fileKeyAllocator.AllocateForRename(
            FileKeyKind.Podcast, podcast.Name, podcast.Id, podcast.FileKey);
    }

    private async Task<bool> DeleteEpisodesFromSearchIndex(CancellationToken c, DomainPodcast podcast)
    {
        var failure = false;
        var episodeGuids = (await episodeProjectionHelper.GetEpisodeIdsByPodcastId(podcast.Id, c)).ToArray();
        var episodeIds = episodeGuids.Select(x => x.ToString()).ToArray();

        try
        {
            var result = await searchClient.DeleteDocumentsAsync("id", episodeIds,
                new IndexDocumentsOptions { ThrowOnAnyError = false }, c);
            failure = result.Value.Results.Any(x => !x.Succeeded);

            if (failure)
            {
                logger.LogError(
                    "Removed {successCount} documents. Failed to remove {failureCount} documents with search-index with ids: {documentIds}.",
                    result.Value.Results.Count(x => x.Succeeded),
                    result.Value.Results.Count(x => !x.Succeeded),
                    string.Join(",", episodeIds.Select(x => $"'{x}'")));
            }
            else
            {
                logger.LogInformation("Removed {successCount} documents. ",
                    result.Value.Results.Count(x => x.Succeeded));
            }
        }
        catch (Exception ex)
        {
            logger.LogError(ex,
                "Exception while deleting documents with search-index with ids: {documentIds}.",
                string.Join(",", episodeIds.Select(x => $"'{x}'")));
            failure = true;
        }

        // D1 mirror: whatever the Azure outcome, best-effort, idempotent, never fails the removal (#1894).
        await CatalogueD1Mirror.DeleteRemovedAsync(d1SearchSync, logger, nameof(DeleteEpisodesFromSearchIndex),
            episodeGuids);

        return !failure;
    }

    private async Task DeleteEpisodesFromShortner(DomainPodcast podcast, CancellationToken c)
    {
        var detachedEpisodes = await episodeProjectionHelper.GetDetachedEpisodesByPodcastId(podcast.Id, c);

        var podcastEpisodes = detachedEpisodes.Select(e => new PodcastEpisode(podcast, e));

        await shortnerService.Delete(podcastEpisodes);
    }
}
