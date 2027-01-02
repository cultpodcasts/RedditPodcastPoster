using Api.Models;
using Api.Services.Discovery;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using RedditPodcastPoster.Models.LateUploads;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using RedditPodcastPoster.PushSubscriptions.Configuration;
using RedditPodcastPoster.PushSubscriptions.Models;
using RedditPodcastPoster.PushSubscriptions.Publishers;

namespace Api.Services.LateUploads;

public interface ILateUploadService
{
    Task<IReadOnlyList<LateUploadView>> ListAsync(LateUploadCaller caller, CancellationToken cancellationToken);

    Task<LateUploadCommandResult> DecideAsync(
        LateUploadDecideRoute route, LateUploadCaller caller, CancellationToken cancellationToken);
}

/// <summary>
/// #2308: who may decide a held late upload, and in what order the writes happen. Curators decide. A supervised
/// curator's choice waits for a supervisor, who may send the same choice (approve) or another one.
/// </summary>
public class LateUploadService(
    ILateUploadHoldStore holdStore,
    ILateUploadApplier applier,
    INotificationPublisher notificationPublisher,
    IOptions<DiscoveryReviewNotificationsOptions> notificationOptions,
    TimeProvider timeProvider,
    ILogger<LateUploadService> logger) : ILateUploadService
{
    public async Task<IReadOnlyList<LateUploadView>> ListAsync(
        LateUploadCaller caller, CancellationToken cancellationToken) =>
        (await holdStore.ListUndecided(cancellationToken))
        .Select(x => new LateUploadView(x, caller.Supervised
            ? caller.CanCurate && x.State == LateUploadHoldState.Open
            : MayApply(x, caller)))
        .ToList();

    public async Task<LateUploadCommandResult> DecideAsync(
        LateUploadDecideRoute route, LateUploadCaller caller, CancellationToken cancellationToken)
    {
        var hold = await holdStore.Get(route.HoldId, cancellationToken);
        if (hold == null)
        {
            return Result(LateUploadCommandStatus.NotFound, "The held upload was not found.");
        }

        if (route.Choice is not { } choice)
        {
            return Result(LateUploadCommandStatus.BadRequest, "A choice is required.");
        }

        if (choice == LateUploadChoice.SameEpisode
                ? hold.Candidates.All(x => x.EpisodeId != route.EpisodeId)
                : route.EpisodeId != null)
        {
            return Result(LateUploadCommandStatus.BadRequest,
                "SameEpisode needs the id of one of the candidates; the other choices take no episode id.");
        }

        if (hold.State == LateUploadHoldState.Decided)
        {
            return Matches(hold.Decision, choice, route.EpisodeId)
                ? Result(LateUploadCommandStatus.Accepted)
                : Result(LateUploadCommandStatus.Conflict, "The upload has already been decided.");
        }

        if (caller.Supervised)
        {
            return await Propose(hold, choice, route.EpisodeId, caller, cancellationToken);
        }

        if (!MayApply(hold, caller))
        {
            return Result(LateUploadCommandStatus.Forbidden, "Forbidden");
        }

        if (hold.State == LateUploadHoldState.Applying && !Matches(hold.Decision, choice, route.EpisodeId))
        {
            return Result(LateUploadCommandStatus.Conflict, "Another choice is being applied.");
        }

        return await Apply(hold, choice, route.EpisodeId, caller, cancellationToken);
    }

    /// <summary>
    /// Without a supervised choice, curators decide. With one, only a supervisor who may review its submitter does.
    /// </summary>
    private static bool MayApply(LateUploadHold hold, LateUploadCaller caller) =>
        hold.Proposal is { } proposal
            ? DiscoverySubmissionRules.CanReview(caller.Review, proposal.SubmitterSubject, proposal.SupervisorSubjects)
            : caller.CanCurate;

    private async Task<LateUploadCommandResult> Propose(
        LateUploadHold hold,
        LateUploadChoice choice,
        Guid? episodeId,
        LateUploadCaller caller,
        CancellationToken cancellationToken)
    {
        if (!caller.CanCurate)
        {
            return Result(LateUploadCommandStatus.Forbidden, "Forbidden");
        }

        if (hold.Proposal is { } waiting && hold.State == LateUploadHoldState.AwaitingApproval &&
            waiting.SubmitterSubject == caller.Review.Subject && waiting.Choice == choice &&
            waiting.EpisodeId == episodeId)
        {
            return Result(LateUploadCommandStatus.Accepted);
        }

        if (hold.State != LateUploadHoldState.Open)
        {
            return Result(LateUploadCommandStatus.Conflict, "A choice is already waiting for a supervisor.");
        }

        hold.State = LateUploadHoldState.AwaitingApproval;
        hold.Proposal = new LateUploadProposal
        {
            Choice = choice,
            EpisodeId = episodeId,
            SubmitterSubject = caller.Review.Subject,
            SupervisorSubjects = caller.SupervisorSubjects.Count > 0 ? caller.SupervisorSubjects.ToArray() : null,
            ProposedUtc = timeProvider.GetUtcNow().UtcDateTime
        };
        if (!await holdStore.TryReplace(hold, cancellationToken))
        {
            return Changed();
        }

        logger.LogInformation("Late upload '{HoldId}': supervised choice {Choice} awaits a supervisor.", hold.Id, choice);
        await NotifySupervisors(hold);
        return Result(LateUploadCommandStatus.Accepted);
    }

    private async Task<LateUploadCommandResult> Apply(
        LateUploadHold hold,
        LateUploadChoice choice,
        Guid? episodeId,
        LateUploadCaller caller,
        CancellationToken cancellationToken)
    {
        // A retry of an interrupted apply: an earlier attempt may have written to the catalogue.
        var retrying = hold.State == LateUploadHoldState.Applying;

        // Claim before writing, so two different choices cannot both reach the catalogue.
        hold.State = LateUploadHoldState.Applying;
        hold.Decision = new LateUploadDecision
        {
            Choice = choice,
            EpisodeId = episodeId,
            DecidedBy = caller.Review.Subject,
            DecidedUtc = timeProvider.GetUtcNow().UtcDateTime
        };
        if (!await holdStore.TryReplace(hold, cancellationToken))
        {
            return Changed();
        }

        string? refusal;
        try
        {
            refusal = await applier.ApplyAsync(hold, cancellationToken);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failure applying choice {Choice} to late upload '{HoldId}'.", choice, hold.Id);
            if (retrying || ex is LateUploadWriteException)
            {
                // Reopening would let another choice contradict what is already in the catalogue.
                return Result(LateUploadCommandStatus.Failed,
                    "Unable to finish applying the choice; send the same choice again.");
            }

            await Reopen(hold);
            return Result(LateUploadCommandStatus.Failed, "Unable to apply the choice; the upload is still held.");
        }

        if (refusal != null)
        {
            await Reopen(hold);
            return Result(LateUploadCommandStatus.Conflict, refusal);
        }

        // The catalogue is written, so the decision is recorded whatever else touched the hold meanwhile.
        hold.State = LateUploadHoldState.Decided;
        await holdStore.Save(hold, CancellationToken.None);
        logger.LogInformation("Late upload '{HoldId}' decided: {Choice}.", hold.Id, choice);
        return Result(LateUploadCommandStatus.Accepted);
    }

    private async Task Reopen(LateUploadHold hold)
    {
        hold.Decision = null;
        hold.State = hold.Proposal == null ? LateUploadHoldState.Open : LateUploadHoldState.AwaitingApproval;
        await holdStore.TryReplace(hold, CancellationToken.None);
    }

    /// <summary>Best effort: the choice is already saved, so a push failure or a slow push does not fail it.</summary>
    private async Task NotifySupervisors(LateUploadHold hold)
    {
        try
        {
            if (notificationOptions.Value.Enabled)
            {
                await notificationPublisher
                    .SendLateUploadApprovalNotification(
                        new LateUploadApprovalNotification(hold.Upload.PodcastName ?? string.Empty, hold.Upload.Title))
                    .WaitAsync(notificationOptions.Value.EffectivePushTimeout);
            }
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Late upload approval push failed for '{HoldId}'; the choice is saved.", hold.Id);
        }
    }

    private static bool Matches(LateUploadDecision? decision, LateUploadChoice choice, Guid? episodeId) =>
        decision != null && decision.Choice == choice && decision.EpisodeId == episodeId;

    private static LateUploadCommandResult Changed() =>
        Result(LateUploadCommandStatus.Conflict, "The held upload changed; reload it.");

    private static LateUploadCommandResult Result(LateUploadCommandStatus status, string? error = null) =>
        new(status, error);
}
