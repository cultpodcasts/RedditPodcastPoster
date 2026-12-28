using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Api.Dtos;
using Api.Models;
using Api.Services.Catalogue;
using Microsoft.Extensions.Logging;
using RedditPodcastPoster.CloudflareRedirect.Models;
using RedditPodcastPoster.CloudflareRedirect.Services;
using RedditPodcastPoster.EntitySearchIndexer.D1Search;
using RedditPodcastPoster.EntitySearchIndexer.Extensions;
using RedditPodcastPoster.EntitySearchIndexer.Services;
using RedditPodcastPoster.Episodes.Curation;
using RedditPodcastPoster.Models.Catalogue;
using RedditPodcastPoster.Models.ContentKinds;
using RedditPodcastPoster.Models.Episodes;
using RedditPodcastPoster.Models.Podcasts;
using RedditPodcastPoster.Models.YouTube;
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
public partial class PodcastMergeJobRunner(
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
    IRedirectService redirectService,
    IEpisodeServiceMaterialiser materialiser,
    TimeProvider timeProvider,
    ILogger<PodcastMergeJobRunner> logger) : IPodcastMergeJobRunner
{
    public const string IndexingLockSource = "Merge";

    private static readonly TimeSpan IndexingHeartbeat = TimeSpan.FromMinutes(1);

    public async Task RunAsync(Guid mergeId, CancellationToken cancellationToken)
    {
        var job = await jobStore.Get(mergeId);
        if (job is not
            {Phase: ParentMergeJobPhase.Queued or ParentMergeJobPhase.Running or ParentMergeJobPhase.Undoing})
        {
            logger.LogWarning("Merge '{mergeId}' has no queued or running job; nothing done.", mergeId);
            return;
        }

        var undo = job.Phase == ParentMergeJobPhase.Undoing;
        var command = undo ? "undo" : "merge";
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
                    $"One of these podcasts is being indexed. Send the {command} again shortly");
                return;
            }

            job.StartedUtc ??= Now();
            if (undo)
            {
                await jobStore.Save(job);
                await Undo(job, claim, cancellationToken);
                return;
            }

            job.Phase = ParentMergeJobPhase.Running;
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
            await Finish(job, ParentMergeJobPhase.Failed, $"The {command} failed unexpectedly. Send it again");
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

        if (await PageRedirect(job.TargetId, job.SourceId) is { } redirect &&
            !await redirectService.IsPodcastRedirectSafe(redirect))
        {
            return RedirectRefused;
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
            if (planned.Action == PodcastMergeActionDto.Move &&
                await episodeRepository.GetEpisode(job.TargetId, episode.Id) is { } copy)
            {
                rows.Add(Row(job, TargetCopyRowId(episode.Id), ParentMergeBackupKind.TargetCopy, job.TargetId, copy));
            }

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

    private static Guid TargetCopyRowId(Guid episodeId) =>
        new(SHA256.HashData(Encoding.UTF8.GetBytes($"target-copy:{episodeId:D}")).AsSpan(0, 16));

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
        if (await ReasonNotToWrite(job, target, source) is { } reason)
        {
            await Finish(job, ParentMergeJobPhase.Failed, reason);
            return;
        }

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

        // Recorded before the redirect and the save, so that undo can reverse either if a later write fails (#2181).
        await backupStore.RecordOutcome(job.Id, source.Id,
            new ParentMergeOutcome {Action = ParentMergeAction.Removed, TargetItemId = target.Id});

        // Before the source is marked removed: a removed source cannot be merged again to retry a failed write.
        if (await PageRedirect(target.Id, source.Id) is { } redirect &&
            !await redirectService.CreatePodcastRedirect(redirect))
        {
            await Finish(job, ParentMergeJobPhase.Failed, RedirectRefused);
            return;
        }

        var current = await podcastRepository.GetPodcast(source.Id) ?? source;
        current.Removed = true;
        current.MergedInto = target.Id;
        await podcastRepository.Save(current);
        await Finish(job, ParentMergeJobPhase.Completed, null);
        logger.LogInformation(
            "Merge '{mergeId}' of podcast '{sourceId}' into '{targetId}' completed: {moved} moved, {merged} merged, {leftBehind} left behind.",
            job.Id, source.Id, target.Id, job.Moved, job.Merged, job.LeftBehind);
    }

    /// <summary>
    /// A queued message can be delivered again long after its job was planned, when a later merge or a kind transfer
    /// has changed these podcasts. A source already marked as merged into this target is this job's own work.
    /// </summary>
    private async Task<string?> ReasonNotToWrite(ParentMergeJob job, Podcast target, Podcast source)
    {
        if (target.IsRemoved() || target.MergedInto != null || (source.IsRemoved() && source.MergedInto != target.Id))
        {
            return "These podcasts have been removed or merged since the merge was planned. Nothing further was changed";
        }

        return await PodcastKindTransferInProgress.Find(kindLocks, kindJobs, target.Id, Now()) is not null ||
               await PodcastKindTransferInProgress.Find(kindLocks, kindJobs, source.Id, Now()) is not null
            ? PodcastMergeEnqueueService.HeldByTransferError
            : null;
    }

    /// <summary>
    /// The redirect of the source's pages to the target's (#2206). The website looks pages up by podcast name, so
    /// there is none when both have the same name, or when another podcast keeps the source's name.
    /// </summary>
    private async Task<PodcastRedirect?> PageRedirect(Guid targetId, Guid sourceId)
    {
        var target = (await podcastRepository.GetPodcast(targetId))!;
        var source = (await podcastRepository.GetPodcast(sourceId))!;
        var oldName = source.Name.Trim();
        var newName = target.Name.Trim();
        if (string.Equals(oldName, newName, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var sameName = await podcastRepository.GetAllBy(x => x.Name == source.Name && x.Id != sourceId).ToListAsync();
        if (sameName.Any(x => !x.IsRemoved()))
        {
            logger.LogWarning(
                "Another podcast is also named '{name}': its pages are not redirected to '{target}'.",
                oldName, newName);
            return null;
        }

        return new PodcastRedirect(oldName, newName);
    }

    private async Task Hold(PodcastMergeClaim claim)
    {
        if (!await claim.Renew(Now()))
        {
            throw new MergeClaimLostException();
        }
    }

    private const string ChangedSincePlanned =
        "An episode changed since the merge was planned. Send the merge again";

    private const string RedirectRefused =
        "The target podcast's name already redirects elsewhere. Remove that redirect, then send the merge again";

    private const string SearchFailed = "Search could not be updated. Nothing further was changed; send the merge again";

    private async Task<string?> Move(
        ParentMergeJob job, Podcast target, Podcast source, ParentMergeBackup row,
        CancellationToken cancellationToken)
    {
        var original = await episodeRepository.GetEpisode(source.Id, row.Id);
        string? ownCopy = null;
        if (await episodeRepository.GetEpisode(target.Id, row.Id) is null)
        {
            // Deleted, removed or held since it was planned: it is not moved.
            if (original is null || original.Removed || original.IsHeldForApproval())
            {
                return null;
            }

            var moved = await episodeRepository.GetEpisode(source.Id, row.Id);
            PlayableAuditCarry.Carry(moved!, moved!);
            moved!.SetPodcastProperties(target);
            await episodeRepository.Save(moved);
            ownCopy = (await episodeRepository.GetEpisodeWithETag(target.Id, row.Id))?.ETag;
        }

        var settled = await Settle(target, source, row.Id, ownCopy);
        if (settled.Error is not null)
        {
            return settled.Error;
        }

        if (!await Publish(target, settled.Episode!, cancellationToken))
        {
            return SearchFailed;
        }

        if (original is not null)
        {
            // Posting does not take the indexing lease, and an edit can land while search is written.
            var again = await Settle(target, source, row.Id, ownCopy is null ? null : settled.ETag);
            if (again.Error is not null)
            {
                return again.Error;
            }

            if (again.Replaced && !await Publish(target, again.Episode!, cancellationToken))
            {
                return SearchFailed;
            }

            settled = again with {Wrote = settled.Wrote || again.Wrote, PreviousETag = settled.PreviousETag};
            // Only the version just checked is deleted: one that has moved on is kept, and so is the target's copy.
            if (again.SourceETag is { } checkedVersion &&
                !await episodeRepository.TryDelete(source.Id, row.Id, checkedVersion))
            {
                return ChangedSincePlanned;
            }
        }

        if (row.Outcome is null || ownCopy is not null || settled.Wrote)
        {
            // A copy edited since this merge wrote it keeps the recorded version, so that undo leaves it alone.
            var recorded = row.Outcome?.ETagAfter;
            var untouched = row.Outcome is null || ownCopy is not null || recorded == settled.PreviousETag;
            var current = await episodeRepository.GetEpisodeWithETag(target.Id, row.Id);
            row.Outcome = new ParentMergeOutcome
            {
                Action = ParentMergeAction.Moved, TargetItemId = row.Id,
                ETagAfter = untouched ? current?.ETag : recorded
            };
            await backupStore.RecordOutcome(job.Id, row.Id, row.Outcome);
        }

        await RedirectShortLink(new PodcastEpisode(target, settled.Episode!), target, settled.Episode!);
        return null;
    }

    /// <summary>A removed or held copy is taken out of search; any other is written to it.</summary>
    private async Task<bool> Publish(Podcast target, Episode episode, CancellationToken cancellationToken)
    {
        if (target.IsRemoved() || episode.Removed || episode.IsHeldForApproval())
        {
            if (!await searchSwap.DeleteAsync([episode.Id], cancellationToken))
            {
                return false;
            }

            await CatalogueD1Mirror.DeleteAsync(d1SearchSync, logger, nameof(Publish), [episode.Id]);
            return true;
        }

        var document = new PodcastEpisode(target, episode).ToEpisodeSearchRecord(includeUnifiedPlayableFields: true);
        if (!await searchSwap.UploadAsync([document], cancellationToken))
        {
            return false;
        }

        await CatalogueD1Mirror.UpsertAsync(d1SearchSync, logger, nameof(Publish),
            [D1SearchDocuments.For(target, episode)]);
        return true;
    }

    private sealed record Settled(
        string? Error, Episode? Episode = null, string? ETag = null, string? PreviousETag = null,
        bool Wrote = false, bool Replaced = false, string? SourceETag = null);

    /// <summary>
    /// Brings the target's copy of a moved episode up to date with the source row, which is about to be deleted. Post
    /// state is carried. Any other difference is taken from the source only while the copy is still the one this run
    /// wrote; otherwise neither side can be chosen and the merge stops with both rows kept.
    /// </summary>
    private async Task<Settled> Settle(Podcast target, Podcast source, Guid id, string? ownCopy)
    {
        var version = await episodeRepository.GetEpisodeWithETag(target.Id, id);
        if (version is null)
        {
            return new Settled("A target episode is gone since the merge was planned. Send the merge again");
        }

        var into = version.Item;
        if (await episodeRepository.GetEpisodeWithETag(source.Id, id) is not { } sourceVersion)
        {
            return new Settled(null, into, version.ETag, version.ETag);
        }

        var latest = sourceVersion.Item;

        var wrote = PostStateCarry.Carry(latest, into);
        var replaced = false;
        var hidden = into.Removed || into.IsHeldForApproval();
        if (!SameContent(latest, into, target, hidden))
        {
            if (ownCopy != version.ETag)
            {
                return new Settled(
                    $"Episode {id} differs between the two podcasts. Make both copies match, then send the merge again");
            }

            var replacement = Copy(latest);
            replacement.SetPodcastProperties(target);
            PostStateCarry.Carry(into, replacement);
            into = replacement;
            wrote = replaced = true;
        }

        if (wrote && !await episodeRepository.TryReplace(into, version.ETag))
        {
            return new Settled(ChangedSincePlanned);
        }

        var etag = wrote ? (await episodeRepository.GetEpisodeWithETag(target.Id, id))?.ETag : version.ETag;
        return new Settled(null, into, etag, version.ETag, wrote, replaced, sourceVersion.ETag);
    }

    /// <summary>The fields posting writes: they are carried between copies, so they do not make two copies differ.</summary>
    private static readonly string[] PostFields =
        ["posted", "tweeted", "tweetPost", "tweetSkipReason", "bluesky", "blueskyPost"];

    private static bool SameContent(Episode left, Episode right, Podcast under, bool ignoreRemoval) =>
        JsonNode.DeepEquals(Content(left, under, ignoreRemoval), Content(right, under, ignoreRemoval));

    private static JsonObject Content(Episode episode, Podcast under, bool ignoreRemoval)
    {
        var copy = Copy(episode);
        copy.SetPodcastProperties(under);
        var content = JsonSerializer.SerializeToNode(copy)!.AsObject();
        var ignored = ignoreRemoval ? PostFields.Append("removed").Append("approvalStatus") : PostFields;
        // The two logs differ as soon as the copy is saved, so a log is never a difference (#2194).
        foreach (var name in ignored.Append("auditLog").Concat(content.Select(x => x.Key).Where(x => x.StartsWith('_'))).ToArray())
        {
            content.Remove(name);
        }

        return content;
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
            if (into.Removed || into.IsHeldForApproval())
            {
                return ChangedSincePlanned;
            }

            var before = JsonSerializer.SerializeToNode(into);
            string? wroteFrom = null;

            var moving = Copy(original);
            await materialiser.MaterialiseAsync(target, into, cancellationToken);
            await materialiser.MaterialiseAsync(source, moving, cancellationToken);
            var keys = LinkKeys(moving);
            if (EpisodeServiceLinks.Move(Copy(moving), Copy(into), keys).Conflicting.Count > 0)
            {
                return ChangedSincePlanned;
            }

            EpisodeServiceLinks.Move(moving, into, keys);
            into.Subjects.AddRange(NewSubjects(into, moving));
            AddMissingExtras(into, moving);
            PostStateCarry.Carry(original, into);
            into.KeepAsPodcast |= original.KeepAsPodcast;
            if (!JsonNode.DeepEquals(before, JsonSerializer.SerializeToNode(into)))
            {
                if (!await episodeRepository.TryReplace(into, version.ETag))
                {
                    return ChangedSincePlanned;
                }

                wroteFrom = version.ETag;
            }

            await Record(job, target, row, targetRow, wroteFrom);
        }

        var document = new PodcastEpisode(target, into).ToEpisodeSearchRecord(includeUnifiedPlayableFields: true);
        if (!await searchSwap.UploadAsync([document], cancellationToken) ||
            !await searchSwap.DeleteAsync([row.Id], cancellationToken))
        {
            return SearchFailed;
        }

        await CatalogueD1Mirror.UpsertAsync(d1SearchSync, logger, nameof(Merge), [D1SearchDocuments.For(target, into)]);
        await CatalogueD1Mirror.DeleteAsync(d1SearchSync, logger, nameof(Merge), [row.Id]);
        if (original is not null &&
            await episodeRepository.GetEpisodeWithETag(source.Id, row.Id) is { } sourceVersion)
        {
            // Read again immediately before the delete: posting does not take the indexing lease.
            var latest = sourceVersion.Item;
            if (!SameContent(latest, original, source, ignoreRemoval: false))
            {
                return ChangedSincePlanned;
            }

            if (await episodeRepository.GetEpisodeWithETag(target.Id, targetRow.Id) is not { } current)
            {
                return ChangedSincePlanned;
            }

            if (PostStateCarry.Carry(latest, current.Item))
            {
                if (!await episodeRepository.TryReplace(current.Item, current.ETag))
                {
                    return ChangedSincePlanned;
                }

                await Record(job, target, row, targetRow, current.ETag);
            }

            if (!await episodeRepository.TryDelete(source.Id, row.Id, sourceVersion.ETag))
            {
                return ChangedSincePlanned;
            }
        }

        var saved = original ?? row.Document!.Value.Deserialize<Episode>()!;
        await RedirectShortLink(new PodcastEpisode(source, saved), target, into);
        return null;
    }

    /// <summary>
    /// Records what the merge did. The first recorded version is kept unless this run wrote a row nobody had edited
    /// since, so that undo still sees an edit made between two runs.
    /// </summary>
    private async Task Record(
        ParentMergeJob job, Podcast target, ParentMergeBackup row, ParentMergeBackup targetRow, string? writtenFrom)
    {
        if (row.Outcome is not null && (writtenFrom is null || row.Outcome.ETagAfter != writtenFrom))
        {
            return;
        }

        var current = await episodeRepository.GetEpisodeWithETag(target.Id, targetRow.Id);
        row.Outcome = Added(row, targetRow, current?.ETag);
        await backupStore.RecordOutcome(job.Id, row.Id, row.Outcome);
    }

    private static List<YouTubeAlternate> MissingAlternates(Episode into, Episode from) =>
        (from.AdditionalYouTube ?? [])
        .Where(x => x.YouTubeId != EpisodeServicePresence.NestedYouTubeId(into) &&
                    into.AdditionalYouTube?.Any(y => y.YouTubeId == x.YouTubeId) != true)
        .ToList();

    private static List<string> MissingGuests(Episode into, Episode from) =>
        (from.Guests ?? [])
        .Where(x => into.Guests?.Contains(x, StringComparer.OrdinalIgnoreCase) != true)
        .ToList();

    private static void AddMissingExtras(Episode into, Episode from)
    {
        if (MissingAlternates(into, from) is {Count: > 0} alternates)
        {
            into.AdditionalYouTube = [..into.AdditionalYouTube ?? [], ..alternates];
        }

        if (MissingGuests(into, from) is {Count: > 0} guests)
        {
            into.Guests = [..into.Guests ?? [], ..guests];
        }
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
            AddedAlternates = MissingAlternates(probe, from).Select(x => x.YouTubeId).ToList(),
            AddedGuests = MissingGuests(into, from),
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
