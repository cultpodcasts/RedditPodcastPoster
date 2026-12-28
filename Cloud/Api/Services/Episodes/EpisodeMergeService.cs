using Api.Models;
using Api.Services.Catalogue;
using Microsoft.Extensions.Logging;
using RedditPodcastPoster.EntitySearchIndexer.D1Search;
using RedditPodcastPoster.EntitySearchIndexer.Extensions;
using RedditPodcastPoster.EntitySearchIndexer.Services;
using RedditPodcastPoster.Episodes.Curation;
using RedditPodcastPoster.Models.Catalogue;
using RedditPodcastPoster.Models.Episodes;
using RedditPodcastPoster.Models.Podcasts;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using RedditPodcastPoster.PodcastServices.Updaters;
using RedditPodcastPoster.UrlShortening.Services;

namespace Api.Services.Episodes;

/// <summary>
/// Merges one or more duplicate podcast episodes into a kept target in the same podcast (RPP #1471).
/// Reuses <see cref="EpisodeServiceLinks.Move"/> for service links (ids + urls + images): a hard conflict
/// (different Spotify / Apple / YouTube / other link already on the target, or between sources in one
/// request) is a 409 and writes nothing. Multi-source conflicts are preflighted on clones against the
/// accumulated planned target before any real episode is mutated. Blank subjects on the target are filled
/// from sources (never ones the curator removed). Order mirrors film-merge: persist the target, push its
/// search document, delete source search documents (failure stops before Cosmos delete of sources — the
/// 500 outcome carries <c>failureIndexing</c> and does <b>not</b> list <c>mergedSourceEpisodeIds</c>),
/// hard-delete source rows, then delete source short links (no redirect).
/// </summary>
public class EpisodeMergeService(
    IPodcastRepository podcastRepository,
    IEpisodeRepository episodeRepository,
    IPlayableSearchDocumentSwap searchSwap,
    ID1SearchSyncClient d1SearchSync,
    IShortnerService shortnerService,
    IEpisodeServiceMaterialiser episodeServiceMaterialiser,
    ILogger<EpisodeMergeService> logger) : IEpisodeMergeService
{
    private static readonly string[] PlatformKeys =
        [ServiceKeys.Spotify, ServiceKeys.Apple, ServiceKeys.YouTube];

    public async Task<EpisodeMergeResult> MergeAsync(EpisodeMergeCommand command, CancellationToken cancellationToken)
    {
        try
        {
            var sourceIds = command.Request.SourceEpisodeIds
                .Where(id => id != Guid.Empty && id != command.TargetEpisodeId)
                .Distinct()
                .ToArray();
            if (sourceIds.Length == 0)
            {
                return new EpisodeMergeResult(
                    EpisodeMergeStatus.BadRequest,
                    Error: "Provide at least one sourceEpisodeId different from the target");
            }

            var podcast = await podcastRepository.GetPodcast(command.PodcastId);
            if (podcast is null)
            {
                return new EpisodeMergeResult(EpisodeMergeStatus.NotFound, Error: "Podcast not found");
            }

            var targetVersion = await episodeRepository.GetEpisodeWithETag(command.PodcastId, command.TargetEpisodeId);
            if (targetVersion is null)
            {
                return new EpisodeMergeResult(EpisodeMergeStatus.NotFound, Error: "Target episode not found");
            }

            var target = targetVersion.Item;
            if (target.Removed)
            {
                return new EpisodeMergeResult(
                    EpisodeMergeStatus.BadRequest,
                    Error: "A removed episode cannot be a merge target");
            }

            if (target.IsHeldForApproval())
            {
                return new EpisodeMergeResult(
                    EpisodeMergeStatus.BadRequest,
                    Error: "An episode held for approval cannot be a merge target");
            }

            var sources = new List<Episode>(sourceIds.Length);
            foreach (var sourceId in sourceIds)
            {
                var source = await episodeRepository.GetEpisode(command.PodcastId, sourceId);
                if (source is null)
                {
                    return new EpisodeMergeResult(
                        EpisodeMergeStatus.NotFound,
                        Error: $"Source episode '{sourceId}' not found in this podcast");
                }

                if (source.Removed)
                {
                    return new EpisodeMergeResult(
                        EpisodeMergeStatus.BadRequest,
                        Error: $"Source episode '{sourceId}' is removed and cannot be merged");
                }

                if (source.IsHeldForApproval())
                {
                    return new EpisodeMergeResult(
                        EpisodeMergeStatus.BadRequest,
                        Error: $"Source episode '{sourceId}' is held for approval and cannot be merged");
                }

                sources.Add(source);
            }

            await episodeServiceMaterialiser.MaterialiseAsync(podcast, target, cancellationToken);
            foreach (var source in sources)
            {
                await episodeServiceMaterialiser.MaterialiseAsync(podcast, source, cancellationToken);
            }

            // Preflight on clones so multi-source conflicts are found against the accumulated planned
            // target before any real episode is mutated. Move only runs after the whole set is clear.
            var conflict = FindServiceLinkConflict(sources, target);
            if (conflict is not null)
            {
                logger.LogWarning(
                    "{method}: Target '{targetId}' already has a different {service} link; sources not merged.",
                    nameof(MergeAsync), target.Id, conflict.Service);
                return new EpisodeMergeResult(
                    EpisodeMergeStatus.Conflict,
                    target.Id,
                    Error: $"Target episode already has a different {conflict.Service} link" +
                           (conflict.TargetUrl is null ? "." : $" ({conflict.TargetUrl}).") +
                           " Merge does not overwrite service links.");
            }

            foreach (var source in sources)
            {
                EpisodeServiceLinks.Move(source, target, KeysToMove(source));
            }

            foreach (var source in sources)
            {
                FillBlankSubjects(target, source);
            }

            // #1898: each source's posted / tweeted / Bluesky state goes with the item, in the target's one write,
            // so a merged episode that was already posted is not posted again under the surviving target.
            foreach (var source in sources)
            {
                PostStateCarry.Carry(source, target);
                target.KeepAsPodcast |= source.KeepAsPodcast;
            }

            if (!await episodeRepository.TryReplace(target, targetVersion.ETag))
            {
                logger.LogWarning(
                    "{method}: Target '{targetId}' changed while merging; send again.",
                    nameof(MergeAsync), target.Id);
                return new EpisodeMergeResult(
                    EpisodeMergeStatus.Failed,
                    target.Id,
                    Error: "The target episode changed; send again");
            }

            var targetDocument = new PodcastEpisode(podcast, target).ToEpisodeSearchRecord();
            if (!await searchSwap.UploadAsync([targetDocument], cancellationToken))
            {
                logger.LogError(
                    "{method}: Search upsert failed for target '{targetId}'. Source rows kept; re-send to resume.",
                    nameof(MergeAsync), target.Id);
                return new EpisodeMergeResult(
                    EpisodeMergeStatus.Failed, target.Id, FailureIndexing: true);
            }

            if (!await searchSwap.DeleteAsync(sourceIds, cancellationToken))
            {
                logger.LogError(
                    "{method}: Search delete failed for source episode(s). Source rows kept; re-send to resume.",
                    nameof(MergeAsync));
                return new EpisodeMergeResult(
                    EpisodeMergeStatus.Failed, target.Id, FailureIndexing: true);
            }

            // D1 mirror (#1885): hard-deleted sources leave the change feed no signal, so delete their D1 rows and
            // upsert the surviving target. Never throws; a D1 failure does not fail the merge.
            await CatalogueD1Mirror.UpsertAsync(d1SearchSync, logger, nameof(MergeAsync),
                [D1SearchDocuments.For(podcast, target)]);
            await CatalogueD1Mirror.DeleteAsync(d1SearchSync, logger, nameof(MergeAsync), sourceIds);

            foreach (var source in sources)
            {
                await episodeRepository.Delete(podcast.Id, source.Id);
            }

            logger.LogInformation(
                "Merged {count} source episode(s) into target '{targetId}' of podcast '{podcastId}'.",
                sources.Count, target.Id, podcast.Id);

            foreach (var source in sources)
            {
                await DeleteShortLink(podcast, source);
            }

            return new EpisodeMergeResult(EpisodeMergeStatus.Accepted, target.Id, sourceIds);
        }
        catch (Exception ex)
        {
            logger.LogError(ex,
                "{method}: Failed to merge episodes into target '{targetId}' of podcast '{podcastId}'.",
                nameof(MergeAsync), command.TargetEpisodeId, command.PodcastId);
            return new EpisodeMergeResult(EpisodeMergeStatus.Failed);
        }
    }

    /// <summary>
    /// Walks sources in request order on clones of each source and of the target. The first hard conflict
    /// against the accumulated planned target wins; real episodes are left untouched.
    /// </summary>
    private static ServiceLinkConflict? FindServiceLinkConflict(IReadOnlyList<Episode> sources, Episode target)
    {
        var workingTarget = CloneEpisode(target);
        foreach (var source in sources)
        {
            var keys = KeysToMove(source);
            var move = EpisodeServiceLinks.Move(CloneEpisode(source), workingTarget, keys);
            if (move.Conflicting.Count > 0)
            {
                var service = move.Conflicting[0];
                return new ServiceLinkConflict(service, EpisodeServicePresence.TryGetUrl(workingTarget, service));
            }
        }

        return null;
    }

    private static Episode CloneEpisode(Episode episode) =>
        System.Text.Json.JsonSerializer.Deserialize<Episode>(
            System.Text.Json.JsonSerializer.Serialize(episode))!;

    private sealed record ServiceLinkConflict(string Service, Uri? TargetUrl);

    /// <summary>
    /// Platform keys plus any other <c>services</c> keys the source carries (streaming destinations, etc.).
    /// </summary>
    private static IReadOnlyList<string> KeysToMove(Episode source)
    {
        var keys = new HashSet<string>(PlatformKeys, StringComparer.Ordinal);
        if (source.Services is not null)
        {
            foreach (var key in source.Services.Keys)
            {
                if (!string.IsNullOrWhiteSpace(key))
                {
                    keys.Add(key);
                }
            }
        }

        return keys.ToList();
    }

    /// <summary>
    /// Adds source subjects the target lacks, never ones the curator removed from the target (film-merge style).
    /// </summary>
    private static void FillBlankSubjects(Episode target, Episode source)
    {
        var added = source.Subjects
            .Where(subject =>
                !target.Subjects.Contains(subject, StringComparer.OrdinalIgnoreCase) &&
                !target.RemovedSubjects.Contains(subject, StringComparer.OrdinalIgnoreCase))
            .ToList();
        if (added.Count > 0)
        {
            target.Subjects.AddRange(added);
        }
    }

    private async Task DeleteShortLink(Podcast podcast, Episode episode)
    {
        try
        {
            var result = await shortnerService.Delete(new PodcastEpisode(podcast, episode));
            if (!result.Success)
            {
                logger.LogWarning(
                    "{method}: Short-link record for merged source '{episodeId}' was not deleted.",
                    nameof(DeleteShortLink), episode.Id);
            }
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "{method}: Short-link delete failed for merged source '{episodeId}'.",
                nameof(DeleteShortLink), episode.Id);
        }
    }
}
