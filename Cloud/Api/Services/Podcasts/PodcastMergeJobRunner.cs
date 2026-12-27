using System.Text.Json;
using Api.Dtos;
using Api.Models;
using Api.Services.Catalogue;
using Microsoft.Extensions.Logging;
using RedditPodcastPoster.EntitySearchIndexer.D1Search;
using RedditPodcastPoster.EntitySearchIndexer.Extensions;
using RedditPodcastPoster.EntitySearchIndexer.Services;
using RedditPodcastPoster.Episodes.Curation;
using RedditPodcastPoster.Models.Catalogue;
using RedditPodcastPoster.Models.ContentKinds;
using RedditPodcastPoster.Models.Episodes;
using RedditPodcastPoster.Models.Podcasts;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using RedditPodcastPoster.PodcastServices.Updaters;
using RedditPodcastPoster.UrlShortening.Extensions;
using RedditPodcastPoster.UrlShortening.Services;

namespace Api.Services.Podcasts;

public interface IPodcastMergeJobRunner
{
    Task RunAsync(Guid mergeId, CancellationToken cancellationToken);
}

/// <summary>
/// Carries out a queued podcast merge (#1921, <c>docs/merge-podcasts-command-design.md</c>). Both podcasts are claimed
/// and their indexing leases held. Every row it will touch is saved and read back before the first write, and the plan
/// is saved with the rows, so a restarted job follows the same plan. Every step is safe to run twice.
/// </summary>
public class PodcastMergeJobRunner(
    IParentMergeJobStore jobStore,
    IParentMergeBackupStore backupStore,
    IParentMergeLockStore mergeLocks,
    IParentKindTransferLockStore kindLocks,
    IParentKindTransferJobStore kindJobs,
    IParentIndexingLockStore indexingLocks,
    IPodcastMergePreviewService previewService,
    IPodcastRepository podcastRepository,
    IEpisodeRepository episodeRepository,
    IPlayableSearchDocumentSwap searchSwap,
    ID1SearchSyncClient d1SearchSync,
    IShortnerService shortnerService,
    IEpisodeServiceMaterialiser materialiser,
    TimeProvider timeProvider,
    ILogger<PodcastMergeJobRunner> logger) : IPodcastMergeJobRunner
{
    public const string IndexingLockSource = "Merge";

    private static readonly TimeSpan IndexingHeartbeat = TimeSpan.FromMinutes(1);

    public async Task RunAsync(Guid mergeId, CancellationToken cancellationToken)
    {
        var job = await jobStore.Get(mergeId);
        if (job is not {Phase: ParentMergeJobPhase.Queued or ParentMergeJobPhase.Running})
        {
            logger.LogWarning("Merge '{mergeId}' has no queued or running job; nothing done.", mergeId);
            return;
        }

        PodcastMergeClaim? claim = null;
        try
        {
            claim = await PodcastMergeClaim.TryTake(mergeLocks, job.TargetId, job.SourceId, mergeId, Now());
            if (claim is null)
            {
                await Finish(job, ParentMergeJobPhase.Failed, PodcastMergeEnqueueService.HeldByMergeError);
                return;
            }

            var ids = new[] {job.TargetId, job.SourceId}.Order().ToArray();
            await using var first = await LeaseIndexing(ids[0]);
            await using var second = first is null ? null : await LeaseIndexing(ids[1]);
            if (second is null)
            {
                await Finish(job, ParentMergeJobPhase.Failed,
                    "One of these podcasts is being indexed. Send the merge again shortly");
                return;
            }

            job.Phase = ParentMergeJobPhase.Running;
            job.StartedUtc ??= Now();
            await jobStore.Save(job);

            if (job.BackedUpRows is null && await PlanAndBackUp(job, cancellationToken) is { } refusal)
            {
                await Finish(job, ParentMergeJobPhase.Failed, refusal);
                return;
            }

            await Apply(job, claim, cancellationToken);
        }
        catch (MergeClaimLostException)
        {
            // Another merge took a marker over as stale: it owns these rows now, so write nothing more.
            logger.LogError("Merge '{mergeId}' lost its claim and stopped.", mergeId);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Merge '{mergeId}' failed.", mergeId);
            await Finish(job, ParentMergeJobPhase.Failed, "The merge failed unexpectedly. Send it again");
        }
        finally
        {
            if (claim is not null)
            {
                await claim.Release();
            }
        }
    }

    private DateTime Now() => timeProvider.GetUtcNow().UtcDateTime;

    private Task<ParentIndexingLease?> LeaseIndexing(Guid podcastId) =>
        ParentIndexingLease.TryStart(
            indexingLocks, timeProvider, podcastId, PodcastMergeClaim.StaleAfter, IndexingHeartbeat,
            IndexingLockSource, logger);

    private async Task Finish(ParentMergeJob job, ParentMergeJobPhase phase, string? reason)
    {
        job.Phase = phase;
        job.FailureReason = reason;
        job.CompletedUtc = Now();
        await RecountAsync(job);
        await jobStore.Save(job);
    }

    private async Task RecountAsync(ParentMergeJob job)
    {
        var actions = await backupStore.GetByMerge(job.Id)
            .Where(x => x.Kind == ParentMergeBackupKind.Episode && x.Outcome != null)
            .Select(x => x.Outcome!.Action)
            .ToListAsync();
        job.Moved = actions.Count(x => x == ParentMergeAction.Moved);
        job.Merged = actions.Count(x => x == ParentMergeAction.Merged);
    }

    /// <returns>Why the merge may not start, or null once every row is saved and read back.</returns>
    private async Task<string?> PlanAndBackUp(ParentMergeJob job, CancellationToken cancellationToken)
    {
        if (await PodcastKindTransferInProgress.Find(kindLocks, kindJobs, job.TargetId, Now()) is not null ||
            await PodcastKindTransferInProgress.Find(kindLocks, kindJobs, job.SourceId, Now()) is not null)
        {
            return PodcastMergeEnqueueService.HeldByTransferError;
        }

        var preview = await previewService.PreviewAsync(job.TargetId, job.SourceId, cancellationToken);
        if (preview.Status != PodcastMergePreviewStatus.Ok)
        {
            return preview.Error ?? "The podcasts could not be read";
        }

        var episodes = preview.Preview!.Episodes;
        if (episodes.Any(x => x.Action == PodcastMergeActionDto.Conflict))
        {
            return "An episode now conflicts. Resolve it first; the merge preview lists it";
        }

        const string changed = "The podcasts changed while the merge was being planned. Send it again";
        var rows = new List<ParentMergeBackup>();
        foreach (var podcastId in new[] {job.TargetId, job.SourceId})
        {
            if (await podcastRepository.GetPodcast(podcastId) is not { } podcast)
            {
                return changed;
            }

            rows.Add(Row(job, podcastId, ParentMergeBackupKind.Podcast, podcastId, podcast));
        }

        foreach (var planned in episodes.Where(x =>
                     x.Action is PodcastMergeActionDto.Move or PodcastMergeActionDto.Merge))
        {
            if (await episodeRepository.GetEpisode(job.SourceId, planned.EpisodeId) is not { } episode)
            {
                return changed;
            }

            var row = Row(job, episode.Id, ParentMergeBackupKind.Episode, job.SourceId, episode);
            row.PlannedAction = ParentMergeAction.Moved;
            if (planned.Action == PodcastMergeActionDto.Merge)
            {
                var targetEpisodeId = planned.TargetEpisodeId!.Value;
                if (await episodeRepository.GetEpisode(job.TargetId, targetEpisodeId) is not { } target)
                {
                    return changed;
                }

                row.PlannedAction = ParentMergeAction.Merged;
                row.PlannedTargetItemId = targetEpisodeId;
                rows.Add(Row(job, target.Id, ParentMergeBackupKind.Episode, job.TargetId, target));
            }

            rows.Add(row);
        }

        foreach (var row in rows)
        {
            await backupStore.TryCreate(row);
        }

        var saved = await backupStore.GetByMerge(job.Id).ToDictionaryAsync(x => x.Id, cancellationToken: cancellationToken);
        var complete = saved.Count == rows.Count && rows.All(expected =>
            saved.TryGetValue(expected.Id, out var stored) &&
            stored.Document is { } document &&
            JsonElement.DeepEquals(document, expected.Document!.Value) &&
            stored.PlannedAction == expected.PlannedAction &&
            stored.PlannedTargetItemId == expected.PlannedTargetItemId);
        if (!complete)
        {
            return "The backup did not read back as written, so nothing was merged. Send the merge again";
        }

        job.BackedUpRows = rows.Count;
        await jobStore.Save(job);
        return null;
    }

    private static ParentMergeBackup Row<T>(
        ParentMergeJob job, Guid itemId, ParentMergeBackupKind kind, Guid ownerId, T document) =>
        new()
        {
            Id = itemId,
            MergeId = job.Id,
            TargetId = job.TargetId,
            SourceId = job.SourceId,
            Kind = kind,
            OwnerId = ownerId,
            Document = JsonSerializer.SerializeToElement(document)
        };

    private async Task Apply(ParentMergeJob job, PodcastMergeClaim claim, CancellationToken cancellationToken)
    {
        var target = await podcastRepository.GetPodcast(job.TargetId)
                     ?? throw new InvalidOperationException($"Target podcast '{job.TargetId}' is gone.");
        var source = await podcastRepository.GetPodcast(job.SourceId)
                     ?? throw new InvalidOperationException($"Source podcast '{job.SourceId}' is gone.");
        var rows = await backupStore.GetByMerge(job.Id).ToDictionaryAsync(x => x.Id, cancellationToken: cancellationToken);
        if (rows.Count != job.BackedUpRows)
        {
            await Finish(job, ParentMergeJobPhase.Failed, "The merge backup is incomplete, so the merge stopped");
            return;
        }

        foreach (var row in rows.Values.Where(x => x.PlannedAction != null).OrderBy(x => x.Id).ToArray())
        {
            await Hold(claim);
            var error = row.PlannedAction == ParentMergeAction.Moved
                ? await Move(job, target, source, row, cancellationToken)
                : await Merge(job, target, source, row, rows[row.PlannedTargetItemId!.Value], cancellationToken);
            if (error is not null)
            {
                await Finish(job, ParentMergeJobPhase.Failed, error);
                return;
            }

            await RecountAsync(job);
            await jobStore.Save(job);
        }

        await Hold(claim);
        var remaining = await episodeRepository.GetByPodcastId(source.Id).ToListAsync(cancellationToken);
        job.LeftBehind = remaining.Count(x => x.Removed || x.IsHeldForApproval());
        if (remaining.Count > job.LeftBehind)
        {
            await Finish(job, ParentMergeJobPhase.Incomplete,
                "Episodes arrived on the source podcast during the merge. Send it again to take them in");
            return;
        }

        var current = await podcastRepository.GetPodcast(source.Id) ?? source;
        current.Removed = true;
        current.MergedInto = target.Id;
        await podcastRepository.Save(current);
        await backupStore.RecordOutcome(job.Id, source.Id,
            new ParentMergeOutcome {Action = ParentMergeAction.Removed, TargetItemId = target.Id});
        await Finish(job, ParentMergeJobPhase.Completed, null);
        logger.LogInformation(
            "Merge '{mergeId}' of podcast '{sourceId}' into '{targetId}' completed: {moved} moved, {merged} merged, {leftBehind} left behind.",
            job.Id, source.Id, target.Id, job.Moved, job.Merged, job.LeftBehind);
    }

    private async Task Hold(PodcastMergeClaim claim)
    {
        if (!await claim.Renew(Now()))
        {
            throw new MergeClaimLostException();
        }
    }

    private const string SearchFailed = "Search could not be updated. Nothing further was changed; send the merge again";

    private async Task<string?> Move(
        ParentMergeJob job, Podcast target, Podcast source, ParentMergeBackup row,
        CancellationToken cancellationToken)
    {
        var original = await episodeRepository.GetEpisode(source.Id, row.Id);
        var moved = await episodeRepository.GetEpisode(target.Id, row.Id);
        if (moved is null)
        {
            // Deleted, removed or held since it was planned: it is not moved.
            if (original is null || original.Removed || original.IsHeldForApproval())
            {
                return null;
            }

            moved = await episodeRepository.GetEpisode(source.Id, row.Id);
            moved!.SetPodcastProperties(target);
            await episodeRepository.Save(moved);
        }

        var written = await episodeRepository.GetEpisodeWithETag(target.Id, row.Id);
        await backupStore.RecordOutcome(job.Id, row.Id, new ParentMergeOutcome
        {
            Action = ParentMergeAction.Moved, TargetItemId = row.Id, ETagAfter = written?.ETag
        });

        var document = new PodcastEpisode(target, moved).ToEpisodeSearchRecord(includeUnifiedPlayableFields: true);
        if (!await searchSwap.UploadAsync([document], cancellationToken))
        {
            return SearchFailed;
        }

        await CatalogueD1Mirror.UpsertAsync(d1SearchSync, logger, nameof(Move),
            [D1SearchDocuments.For(target, moved)]);
        if (original is not null)
        {
            await episodeRepository.Delete(source.Id, row.Id);
        }

        await RedirectShortLink(new PodcastEpisode(target, moved), target, moved);
        return null;
    }

    private async Task<string?> Merge(
        ParentMergeJob job, Podcast target, Podcast source, ParentMergeBackup row, ParentMergeBackup targetRow,
        CancellationToken cancellationToken)
    {
        var original = await episodeRepository.GetEpisode(source.Id, row.Id);
        var mergedAlready = row.Outcome is not null;
        if (!mergedAlready && (original is null || original.Removed || original.IsHeldForApproval()))
        {
            // Deleted, removed or held since it was planned: it is not merged.
            return null;
        }

        var version = await episodeRepository.GetEpisodeWithETag(target.Id, targetRow.Id);
        if (version is null)
        {
            return "A target episode is gone since the merge was planned. Send the merge again";
        }

        var into = version.Item;
        if (original is not null)
        {
            const string changed = "An episode changed since the merge was planned. Send the merge again";
            if (into.Removed || into.IsHeldForApproval())
            {
                return changed;
            }

            var moving = Copy(original);
            await materialiser.MaterialiseAsync(target, into, cancellationToken);
            await materialiser.MaterialiseAsync(source, moving, cancellationToken);
            var keys = LinkKeys(moving);
            if (EpisodeServiceLinks.Move(Copy(moving), Copy(into), keys).Conflicting.Count > 0)
            {
                return changed;
            }

            EpisodeServiceLinks.Move(moving, into, keys);
            into.Subjects.AddRange(NewSubjects(into, moving));
            PostStateCarry.Carry(original, into);
            if (!await episodeRepository.TryReplace(into, version.ETag))
            {
                return changed;
            }

            var written = await episodeRepository.GetEpisodeWithETag(target.Id, into.Id);
            await backupStore.RecordOutcome(job.Id, row.Id, Added(row, targetRow, written?.ETag));
        }

        var document = new PodcastEpisode(target, into).ToEpisodeSearchRecord(includeUnifiedPlayableFields: true);
        if (!await searchSwap.UploadAsync([document], cancellationToken) ||
            !await searchSwap.DeleteAsync([row.Id], cancellationToken))
        {
            return SearchFailed;
        }

        await CatalogueD1Mirror.UpsertAsync(d1SearchSync, logger, nameof(Merge), [D1SearchDocuments.For(target, into)]);
        await CatalogueD1Mirror.DeleteAsync(d1SearchSync, logger, nameof(Merge), [row.Id]);
        if (original is not null)
        {
            await episodeRepository.Delete(source.Id, row.Id);
        }

        var saved = original ?? row.Document!.Value.Deserialize<Episode>()!;
        await RedirectShortLink(new PodcastEpisode(source, saved), target, into);
        return null;
    }

    /// <summary>What the merge added, worked out from the two saved documents so a re-run records the same.</summary>
    private static ParentMergeOutcome Added(ParentMergeBackup row, ParentMergeBackup targetRow, string? etag)
    {
        var from = row.Document!.Value.Deserialize<Episode>()!;
        var into = targetRow.Document!.Value.Deserialize<Episode>()!;
        var subjects = NewSubjects(into, from);
        var probe = Copy(into);
        var moved = EpisodeServiceLinks.Move(Copy(from), probe, LinkKeys(from)).Moved;
        return new ParentMergeOutcome
        {
            Action = ParentMergeAction.Merged,
            TargetItemId = targetRow.Id,
            AddedServices = moved.Where(key => !Holds(into, key)).ToList(),
            AddedSubjects = subjects,
            ETagAfter = etag
        };
    }

    private static bool Holds(Episode episode, string key) =>
        EpisodeServicePresence.TryGetUrl(episode, key) is not null ||
        key switch
        {
            ServiceKeys.Spotify => !string.IsNullOrWhiteSpace(EpisodeServicePresence.SpotifyEpisodeId(episode)),
            ServiceKeys.Apple => EpisodeServicePresence.AppleEpisodeId(episode) is not null,
            ServiceKeys.YouTube => !string.IsNullOrWhiteSpace(EpisodeServicePresence.NestedYouTubeId(episode)),
            _ => false
        };

    private static List<string> LinkKeys(Episode episode) =>
        new[] {ServiceKeys.Spotify, ServiceKeys.Apple, ServiceKeys.YouTube}
            .Concat(episode.Services?.Keys.Where(x => !string.IsNullOrWhiteSpace(x)) ?? [])
            .Distinct(StringComparer.Ordinal)
            .ToList();

    private static List<string> NewSubjects(Episode into, Episode from) =>
        from.Subjects
            .Where(x => !into.Subjects.Contains(x, StringComparer.OrdinalIgnoreCase) &&
                        !into.RemovedSubjects.Contains(x, StringComparer.OrdinalIgnoreCase))
            .ToList();

    private static Episode Copy(Episode episode) =>
        JsonSerializer.Deserialize<Episode>(JsonSerializer.Serialize(episode))!;

    private async Task RedirectShortLink(PodcastEpisode link, Podcast target, Episode episode)
    {
        try
        {
            var path = CatalogueShortId.PlayablePath(target.Name.Trim(), episode.Id, ContentKind.Episode);
            if (!(await shortnerService.Redirect(link, path)).Success)
            {
                logger.LogWarning("Short link of episode '{episodeId}' was not redirected to '{path}'.",
                    link.Episode.Id, path);
            }
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Short-link redirect failed for merged episode '{episodeId}'.", link.Episode.Id);
        }
    }

    private sealed class MergeClaimLostException : Exception;
}
