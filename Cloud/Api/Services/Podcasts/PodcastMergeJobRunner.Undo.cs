using System.Text.Json;
using Microsoft.Extensions.Logging;
using RedditPodcastPoster.CloudflareRedirect.Models;
using RedditPodcastPoster.Episodes.Curation;
using RedditPodcastPoster.Models.Catalogue;
using RedditPodcastPoster.Models.Episodes;
using RedditPodcastPoster.Models.Podcasts;

namespace Api.Services.Podcasts;

/// <summary>
/// Undo (#2181): puts back what one merge changed, from its backup, newest step first. A row is only touched while it
/// is still the version the merge wrote (or already reads as its backup, after a stopped undo); anything else is
/// listed as skipped. Post state the merge carried stays where it is. Every step is safe to run twice.
/// </summary>
public partial class PodcastMergeJobRunner
{
    public const string ChangedSinceMerge = "Changed since the merge, so it was left as it is";
    public const string GoneSinceMerge = "No longer there, so it was not restored";
    public const string StoppedPartWay = "The merge stopped part way through this episode. Check both podcasts";
    public const string BothCopiesKept = "Changed during the undo, so both copies were kept";

    private const string UndoSearchFailed = "Search could not be updated. Send the undo again";

    private sealed record Unmade(string? Skipped = null, string? Error = null, bool Restored = false);

    private async Task Undo(ParentMergeJob job, PodcastMergeClaim claim, CancellationToken cancellationToken)
    {
        var target = await podcastRepository.GetPodcast(job.TargetId)
                     ?? throw new InvalidOperationException($"Target podcast '{job.TargetId}' is gone.");
        var source = await podcastRepository.GetPodcast(job.SourceId)
                     ?? throw new InvalidOperationException($"Source podcast '{job.SourceId}' is gone.");
        if (target.IsRemoved() || target.MergedInto != null)
        {
            await Finish(job, ParentMergeJobPhase.Failed,
                "The target podcast has been removed or merged since. Nothing was undone");
            return;
        }

        if (await PodcastKindTransferInProgress.Find(kindLocks, kindJobs, target.Id, Now()) is not null ||
            await PodcastKindTransferInProgress.Find(kindLocks, kindJobs, source.Id, Now()) is not null)
        {
            await Finish(job, ParentMergeJobPhase.Failed, PodcastMergeEnqueueService.HeldByTransferError);
            return;
        }

        var rows = await backupStore.GetByMerge(job.Id).ToDictionaryAsync(x => x.Id, cancellationToken: cancellationToken);
        if (rows.Count != job.BackedUpRows)
        {
            await Finish(job, ParentMergeJobPhase.Failed, "The merge backup is incomplete, so nothing was undone");
            return;
        }

        job.Restored = 0;
        job.Skipped = [];
        if (await RestoreSource(job, target, rows[job.SourceId], rows[job.TargetId]) is { } sourceError)
        {
            await Finish(job, ParentMergeJobPhase.Failed, sourceError);
            return;
        }

        source = await podcastRepository.GetPodcast(job.SourceId) ?? source;
        foreach (var row in rows.Values.Where(x => x.PlannedAction != null).OrderByDescending(x => x.Id).ToArray())
        {
            await Hold(claim);
            var unmade = row.Outcome?.Undone == true
                ? new Unmade(Restored: true)
                : row.PlannedAction == ParentMergeAction.Moved
                    ? await UnMove(target, source, row, rows.GetValueOrDefault(TargetCopyRowId(row.Id)),
                        cancellationToken)
                    : await UnMerge(target, source, row, rows[row.PlannedTargetItemId!.Value], cancellationToken);
            if (unmade.Error is not null)
            {
                await Finish(job, ParentMergeJobPhase.Failed, unmade.Error);
                return;
            }

            if (unmade.Skipped is not null)
            {
                job.Skipped.Add(new ParentMergeSkipped {Id = row.Id, Reason = unmade.Skipped});
            }

            if (unmade.Restored)
            {
                job.Restored++;
                if (row.Outcome is {Undone: false} outcome)
                {
                    outcome.Undone = true;
                    await backupStore.RecordOutcome(job.Id, row.Id, outcome);
                }
            }

            await jobStore.Save(job);
        }

        await Finish(job, ParentMergeJobPhase.Undone, null);
        logger.LogInformation(
            "Merge '{mergeId}' of podcast '{sourceId}' into '{targetId}' undone: {restored} restored, {skipped} skipped.",
            job.Id, source.Id, target.Id, job.Restored, job.Skipped.Count);
    }

    /// <summary>
    /// Brings the source podcast back and drops the redirect of its pages. Only the two members the merge set are put
    /// back, so anything edited on the podcast since stays.
    /// </summary>
    private async Task<string?> RestoreSource(
        ParentMergeJob job, Podcast target, ParentMergeBackup sourceRow, ParentMergeBackup targetRow)
    {
        var current = await podcastRepository.GetPodcast(job.SourceId)
                      ?? throw new InvalidOperationException($"Source podcast '{job.SourceId}' is gone.");
        if (sourceRow.Outcome is not {Action: ParentMergeAction.Removed} outcome)
        {
            // This merge never reached the removal, so a later one did it: its rows cannot come back before that is undone.
            return current.MergedInto == target.Id
                ? "A later merge removed the source podcast. Undo that merge first"
                : null;
        }

        if (outcome.Undone)
        {
            return null;
        }

        var saved = sourceRow.Document!.Value.Deserialize<Podcast>()!;
        if (current.MergedInto == target.Id)
        {
            current.Removed = saved.Removed;
            current.MergedInto = saved.MergedInto;
            await podcastRepository.Save(current);
        }

        var targetName = targetRow.Document!.Value.Deserialize<Podcast>()!.Name.Trim();
        if (!string.Equals(saved.Name.Trim(), targetName, StringComparison.OrdinalIgnoreCase) &&
            !await redirectService.RemovePodcastRedirect(new PodcastRedirect(saved.Name.Trim(), targetName)))
        {
            return "The redirect of the source podcast's pages could not be removed. Send the undo again";
        }

        outcome.Undone = true;
        await backupStore.RecordOutcome(job.Id, sourceRow.Id, outcome);
        return null;
    }

    private async Task<Unmade> UnMove(
        Podcast target, Podcast source, ParentMergeBackup row, ParentMergeBackup? copyRow,
        CancellationToken cancellationToken)
    {
        var version = await episodeRepository.GetEpisodeWithETag(target.Id, row.Id);
        var back = await episodeRepository.GetEpisode(source.Id, row.Id);
        var saved = row.Document!.Value.Deserialize<Episode>()!;
        if (row.Outcome is null)
        {
            // Never recorded: only a copy the merge made and nobody has touched is safe to take away.
            if (version is null || (copyRow is not null && back is not null))
            {
                return new Unmade();
            }

            if (back is null || !SameContent(back, version.Item, source, ignoreRemoval: false))
            {
                return new Unmade(StoppedPartWay);
            }
        }
        else if (version is null)
        {
            if (back is null)
            {
                return new Unmade(GoneSinceMerge);
            }

            return await Republish(source, back, cancellationToken);
        }
        else if (version.ETag != row.Outcome.ETagAfter)
        {
            return new Unmade(ChangedSinceMerge);
        }

        if (back is null)
        {
            back = saved;
            PostStateCarry.Carry(version!.Item, back);
            // The history has followed the row, so it comes back with it.
            back.AuditLog = version.Item.AuditLog ?? back.AuditLog;
            await episodeRepository.Restore(back);
        }
        else if (!SameContent(back, saved, source, ignoreRemoval: false))
        {
            return new Unmade(ChangedSinceMerge);
        }
        else
        {
            // Posting state set on the target's copy stays with the episode.
            var held = await episodeRepository.GetEpisodeWithETag(source.Id, row.Id);
            if (PostStateCarry.Carry(version!.Item, held!.Item))
            {
                if (!await episodeRepository.TryReplace(held.Item, held.ETag))
                {
                    return new Unmade(BothCopiesKept);
                }

                back = held.Item;
            }
        }

        if (!await Publish(source, back, cancellationToken))
        {
            return new Unmade(Error: UndoSearchFailed);
        }

        // Read again: posting does not take the indexing lease, and can land while search is written.
        var latest = await episodeRepository.GetEpisodeWithETag(target.Id, row.Id);
        if (latest is not null && latest.ETag != version!.ETag)
        {
            return new Unmade(BothCopiesKept);
        }

        if (copyRow is null)
        {
            // Conditional: a change can still land between that read and this delete.
            if (latest is not null && !await episodeRepository.TryDelete(target.Id, row.Id, latest.ETag))
            {
                return new Unmade(BothCopiesKept);
            }
        }
        else if (latest is not null)
        {
            // The target had its own copy before this merge, so it goes back to that rather than away.
            var copy = copyRow.Document!.Value.Deserialize<Episode>()!;
            PostStateCarry.Carry(latest.Item, copy);
            if (!SameContent(latest.Item, copy, target, ignoreRemoval: false) &&
                !await episodeRepository.TryReplace(copy, latest.ETag))
            {
                return new Unmade(BothCopiesKept);
            }
        }

        await RestoreShortLink(new PodcastEpisode(source, back));
        return new Unmade(Restored: true);
    }

    private async Task<Unmade> UnMerge(
        Podcast target, Podcast source, ParentMergeBackup row, ParentMergeBackup targetRow,
        CancellationToken cancellationToken)
    {
        var version = await episodeRepository.GetEpisodeWithETag(target.Id, targetRow.Id);
        if (version is null)
        {
            return new Unmade(GoneSinceMerge);
        }

        var before = targetRow.Document!.Value.Deserialize<Episode>()!;
        var into = version.Item;
        var back = await episodeRepository.GetEpisode(source.Id, row.Id);
        if (!SameContent(into, before, target, ignoreRemoval: false))
        {
            if (row.Outcome is null)
            {
                return new Unmade(StoppedPartWay);
            }

            if (version.ETag != row.Outcome.ETagAfter)
            {
                return new Unmade(ChangedSinceMerge);
            }

            PostStateCarry.Carry(into, before);
            if (!await episodeRepository.TryReplace(before, version.ETag))
            {
                return new Unmade(ChangedSinceMerge);
            }

            into = before;
        }
        else if (row.Outcome is null)
        {
            return new Unmade();
        }

        var saved = row.Document!.Value.Deserialize<Episode>()!;
        if (back is null)
        {
            back = saved;
            await episodeRepository.Restore(back);
        }
        else if (!SameContent(back, saved, source, ignoreRemoval: false))
        {
            return new Unmade(ChangedSinceMerge);
        }

        if (!await Publish(target, into, cancellationToken))
        {
            return new Unmade(Error: UndoSearchFailed);
        }

        return await Republish(source, back, cancellationToken);
    }

    private async Task<Unmade> Republish(Podcast source, Episode episode, CancellationToken cancellationToken)
    {
        if (!await Publish(source, episode, cancellationToken))
        {
            return new Unmade(Error: UndoSearchFailed);
        }

        await RestoreShortLink(new PodcastEpisode(source, episode));
        return new Unmade(Restored: true);
    }

    private async Task RestoreShortLink(PodcastEpisode link)
    {
        try
        {
            if (!(await shortnerService.Restore(link)).Success)
            {
                logger.LogWarning("Short link of episode '{episodeId}' was not restored.", link.Episode.Id);
            }
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Short-link restore failed for episode '{episodeId}'.", link.Episode.Id);
        }
    }
}
