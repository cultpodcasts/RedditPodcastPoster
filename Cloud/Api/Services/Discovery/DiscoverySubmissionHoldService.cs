using RedditPodcastPoster.PushSubscriptions.Configuration;
using Api.Models;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using RedditPodcastPoster.Models.Discovery;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using RedditPodcastPoster.PushSubscriptions.Models;
using RedditPodcastPoster.PushSubscriptions.Publishers;

namespace Api.Services.Discovery;

public class DiscoverySubmissionHoldService(
    IDiscoveryResultsRepository discoveryResultsRepository,
    IDiscoverySubmissionsRepository discoverySubmissionsRepository,
    IDiscoveryResultsService discoveryResultsService,
    TimeProvider timeProvider,
    INotificationPublisher notificationPublisher,
    IOptions<DiscoveryReviewNotificationsOptions> notificationOptions,
    ILogger<DiscoverySubmissionHoldService> logger) : IDiscoverySubmissionHoldService
{
    public const string SubmittedAction = "Submitted";

    public async Task<DiscoverySubmissionHoldResult> HoldAsync(
        DiscoverySubmitRequest request,
        string submitterSubject,
        IReadOnlyList<string> supervisorSubjects,
        CancellationToken cancellationToken)
    {
        var documentIds = request.DiscoveryResultsDocumentIds.Distinct().ToArray();
        var moved = new List<Guid>();
        Guid? attemptedSubmissionId = null;
        try
        {
            var idempotencyKey = DiscoverySubmitterNotesRules.Text(request.IdempotencyKey);
            if (idempotencyKey is not null)
            {
                // A released submission holds nothing, so it never answers for its key.
                var keyed = await FindOwn(submitterSubject,
                    x => x.IdempotencyKey == idempotencyKey && x.Status != DiscoverySubmissionStatus.Released,
                    cancellationToken);
                var replayed = keyed.FirstOrDefault(x =>
                    x.DiscoveryResultsDocumentIds.ToHashSet().SetEquals(documentIds));
                if (replayed is not null)
                {
                    logger.LogInformation(
                        "Supervised discovery submit repeated; submission '{SubmissionId}' already exists.",
                        replayed.Id);
                    return new DiscoverySubmissionHoldResult(DiscoverySubmissionHoldStatus.Held, replayed.Id);
                }

                if (keyed.Length > 0)
                {
                    logger.LogWarning(
                        "Supervised discovery submit refused; idempotency key already used over other reports.");
                    return new DiscoverySubmissionHoldResult(DiscoverySubmissionHoldStatus.IdempotencyKeyReused,
                        ExistingSubmissionIds: keyed.Select(x => x.Id).ToArray());
                }
            }

            var documents = await discoveryResultsService.GetDocuments(documentIds);
            var unavailable = documentIds
                .Where(id => documents.All(d => d.Id != id || d.State != DiscoveryResultsDocumentState.Unprocessed))
                .ToArray();
            if (documentIds.Length == 0 || unavailable.Length > 0)
            {
                logger.LogWarning("Supervised discovery submit refused; unavailable reports: {DocumentIds}.",
                    string.Join(",", unavailable));
                return new DiscoverySubmissionHoldResult(DiscoverySubmissionHoldStatus.Conflict,
                    UnavailableDocumentIds: unavailable,
                    ExistingSubmissionIds: await OwnOver(submitterSubject, unavailable, cancellationToken));
            }

            var knownResultIds = documents.SelectMany(d => d.DiscoveryResults).Select(r => r.Id).ToHashSet();
            var acceptedResultIds = request.ResultIds.Distinct().ToArray();
            var unknownResultIds = acceptedResultIds.Where(id => !knownResultIds.Contains(id)).ToArray();
            if (unknownResultIds.Length > 0)
            {
                // Refuse rather than silently drop: the submitter (often an AI) must learn its input was wrong,
                // and the stored accepted set must be exactly what it sent for the supervisor diff.
                logger.LogWarning("Supervised discovery submit refused; result ids not in the submitted reports: {ResultIds}.",
                    string.Join(",", unknownResultIds));
                return new DiscoverySubmissionHoldResult(DiscoverySubmissionHoldStatus.InvalidResultIds,
                    UnknownResultIds: unknownResultIds);
            }

            var suggestionErrors = DiscoverySubjectSuggestionRules.Validate(request.SubjectSuggestions, knownResultIds);
            if (suggestionErrors.Count > 0)
            {
                logger.LogWarning("Supervised discovery submit refused; invalid subject suggestions: {Errors}.",
                    string.Join(" ", suggestionErrors));
                return new DiscoverySubmissionHoldResult(DiscoverySubmissionHoldStatus.InvalidSubjectSuggestions,
                    SubjectSuggestionErrors: suggestionErrors);
            }

            var noteErrors = DiscoverySubmitterNotesRules.Validate(request, knownResultIds);
            if (noteErrors.Count > 0)
            {
                logger.LogWarning("Supervised discovery submit refused; invalid submitter notes: {Errors}.",
                    string.Join(" ", noteErrors));
                return new DiscoverySubmissionHoldResult(DiscoverySubmissionHoldStatus.InvalidSubmitterNotes,
                    SubmitterNoteErrors: noteErrors);
            }

            var now = timeProvider.GetUtcNow().UtcDateTime;
            var submission = new DiscoverySubmission
            {
                Id = Guid.NewGuid(),
                Status = DiscoverySubmissionStatus.Pending,
                SubmitterSubject = submitterSubject,
                SubmitterDisplayName = request.SubmitterDisplayName,
                SubmittedAt = now,
                DiscoveryResultsDocumentIds = documentIds,
                SubmitterAcceptedResultIds = acceptedResultIds,
                SubjectSuggestions = DiscoverySubjectSuggestionRules.ToStored(request.SubjectSuggestions),
                IdempotencyKey = idempotencyKey,
                SubmissionNote = DiscoverySubmitterNotesRules.Text(request.SubmissionNote),
                SubmitterItems = DiscoverySubmitterNotesRules.ToStored(request.SubmitterItems),
                SupervisorSubjects = supervisorSubjects.Count > 0 ? supervisorSubjects.ToArray() : null,
                History = [new DiscoverySubmissionHistoryEntry { At = now, ActorSubject = submitterSubject, Action = SubmittedAction }]
            };

            foreach (var documentId in documentIds)
            {
                if (!await discoveryResultsRepository.TryTransitionState(documentId,
                        DiscoveryResultsDocumentState.Unprocessed, DiscoveryResultsDocumentState.PendingSupervisor,
                        cancellationToken))
                {
                    await Release(moved, cancellationToken);
                    return new DiscoverySubmissionHoldResult(DiscoverySubmissionHoldStatus.Conflict,
                        UnavailableDocumentIds: [documentId],
                        ExistingSubmissionIds: await OwnOver(submitterSubject, [documentId], cancellationToken));
                }

                moved.Add(documentId);
            }

            attemptedSubmissionId = submission.Id;
            await discoverySubmissionsRepository.Save(submission, cancellationToken);
            await discoveryResultsService.UpdateDiscoveryInfoContent();
            logger.LogInformation(
                "Held supervised discovery submission '{SubmissionId}' by '{Submitter}' for {DocumentCount} reports.",
                submission.Id, submitterSubject, documentIds.Length);
            await NotifyNewReview(submission);
            return new DiscoverySubmissionHoldResult(DiscoverySubmissionHoldStatus.Held, submission.Id);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failure holding supervised discovery submission.");
            if (attemptedSubmissionId is { } submissionId)
            {
                // The save may have committed before throwing; never leave a Pending submission over released reports.
                try
                {
                    await discoverySubmissionsRepository.Delete(submissionId, CancellationToken.None);
                }
                catch (Exception deleteEx)
                {
                    logger.LogError(deleteEx,
                        "Failure deleting orphaned discovery submission '{SubmissionId}'; apply must re-check report state.",
                        submissionId);
                }
            }

            await Release(moved, CancellationToken.None);
            return new DiscoverySubmissionHoldResult(DiscoverySubmissionHoldStatus.Failed);
        }
    }

    /// <summary>The caller's own submissions still holding, or already applied over, any of these reports.</summary>
    private async Task<Guid[]> OwnOver(string submitterSubject, IReadOnlyCollection<Guid> documentIds,
        CancellationToken cancellationToken)
    {
        try
        {
            var own = await FindOwn(submitterSubject,
                x => x.Status != DiscoverySubmissionStatus.Released &&
                     x.DiscoveryResultsDocumentIds.Any(documentIds.Contains),
                cancellationToken);
            return own.Select(x => x.Id).ToArray();
        }
        catch (Exception ex)
        {
            // The refusal stands without the ids; a failed lookup must not turn the conflict into a failure.
            logger.LogWarning(ex, "Failure finding the submitter's submissions over held reports.");
            return [];
        }
    }

    /// <summary>Only ever the caller's own: reading others' submissions is not widened by a repeat check.</summary>
    private async Task<DiscoverySubmission[]> FindOwn(string submitterSubject, Func<DiscoverySubmission, bool> match,
        CancellationToken cancellationToken)
    {
        var found = new List<DiscoverySubmission>();
        await foreach (var submission in discoverySubmissionsRepository
                           .GetBySubmitter(submitterSubject, cancellationToken))
        {
            if (match(submission))
            {
                found.Add(submission);
            }
        }

        return found.ToArray();
    }

    /// <summary>
    /// Best-effort push once the Pending submission is saved. Never throws: the review is already held, so a push
    /// failure must not fail the submit or trigger the cleanup path.
    /// </summary>
    private async Task NotifyNewReview(DiscoverySubmission submission)
    {
        try
        {
            if (!notificationOptions.Value.Enabled)
            {
                return;
            }

            var timeout = notificationOptions.Value.EffectivePushTimeout;
            var send = notificationPublisher.SendDiscoveryReviewNotification(new DiscoveryReviewNotification(
                submission.Id, submission.DiscoveryResultsDocumentIds.Length,
                submission.SubmitterAcceptedResultIds.Length));
            try
            {
                await send.WaitAsync(timeout);
            }
            catch (TimeoutException)
            {
                // The send is abandoned, not cancelled: observe its eventual outcome so a late fault is never unobserved.
                _ = send.ContinueWith(
                    t => logger.LogWarning(t.Exception,
                        "Discovery review push failed after timeout for submission '{SubmissionId}'.", submission.Id),
                    CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
                    TaskScheduler.Default);
                logger.LogWarning(
                    "Discovery review push failed: timed out after {Timeout} for submission '{SubmissionId}'; the submission is held.",
                    timeout, submission.Id);
            }
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Discovery review push failed for submission '{SubmissionId}'; the submission is held.",
                submission.Id);
        }
    }

    private async Task Release(IEnumerable<Guid> documentIds, CancellationToken cancellationToken)
    {
        foreach (var id in documentIds)
        {
            try
            {
                await discoveryResultsRepository.TryTransitionState(id,
                    DiscoveryResultsDocumentState.PendingSupervisor, DiscoveryResultsDocumentState.Unprocessed,
                    cancellationToken);
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Failure releasing report '{DocumentId}' back to Unprocessed.", id);
            }
        }
    }
}
