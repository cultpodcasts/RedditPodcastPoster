using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using RedditPodcastPoster.Models.StagedSubmissions;
using RedditPodcastPoster.PodcastServices.Abstractions.Models;
using RedditPodcastPoster.UrlSubmission.Models;
using RedditPodcastPoster.UrlSubmission.Staging;

namespace SubmitUrl;

/// <summary>
/// <c>SubmitUrl --stage</c> (#1689 / S17): stages each URL as a <see cref="StagedSubmission"/> instead of persisting,
/// and reports the staged id, guess and proposed parent. Needs <c>submitStaging:Enabled</c>: with the flag off the
/// staging service would submit immediately, so <see cref="Validate"/> refuses before anything runs. Rejects, enrich
/// and already-exists stay immediate (nothing staged).
/// </summary>
public class SubmitUrlStager(
    IStagedSubmissionService stagedSubmissionService,
    IOptions<SubmitStagingOptions> submitStagingOptions,
    ILogger<SubmitUrlStager> logger)
{
    /// <summary>The operator subject staged items are attributed to.</summary>
    public const string OperatorSubject = "cli:SubmitUrl";

    /// <summary>Throws a clear error when --stage cannot run, so the flag is never silently ignored.</summary>
    public void Validate(SubmitUrlRequest request)
    {
        if (!submitStagingOptions.Value.Enabled)
        {
            throw new InvalidOperationException(
                "--stage needs submitStaging:Enabled to be on; it is off, so nothing was submitted or staged.");
        }

        if (request.DryRun)
        {
            throw new InvalidOperationException("--stage cannot be combined with --dry-run (staging writes a staged item).");
        }

        if (request.RefreshMeta || request.EpisodeIds?.Any() == true)
        {
            throw new InvalidOperationException(
                "--stage cannot be combined with --refresh-meta or --episode-id: those refresh existing episodes immediately.");
        }
    }

    /// <summary>Stages one URL. Returns the outcome; the caller never persists for a staged result.</summary>
    public async Task<StageOutcome> Stage(
        Uri url, SubmitOptions submitOptions, IndexingContext indexingContext, CancellationToken cancellationToken)
    {
        var submitter = new StagedSubmissionSubmitter { Subject = OperatorSubject, Permission = "curate" };
        var outcome = await stagedSubmissionService.Stage(url, submitter, indexingContext, submitOptions,
            cancellationToken);
        switch (outcome.Kind)
        {
            case StageOutcomeKind.Staged or StageOutcomeKind.AlreadyStaged or StageOutcomeKind.StagedByOther:
                await Report(url, outcome, cancellationToken);
                break;
            case StageOutcomeKind.Rejected:
                logger.LogWarning("Not staged '{Url}': {Message}", url, outcome.RejectionMessage);
                break;
            default:
                logger.LogInformation("Not staged '{Url}': handled immediately ({Result}).", url,
                    outcome.ImmediateResult);
                break;
        }

        return outcome;
    }

    private async Task Report(Uri url, StageOutcome outcome, CancellationToken cancellationToken)
    {
        var id = outcome.StagedSubmissionId!.Value;
        var staged = await stagedSubmissionService.Get(id, cancellationToken);
        var parent = staged?.ProposedParent;
        logger.LogInformation(
            "{Kind} '{Url}' as staged item {StagedSubmissionId}: guess {GuessKind} ({Confidence}), proposed parent {ParentMode} {ParentKind} '{ParentName}'.",
            outcome.Kind, url, id, staged?.Guess?.Kind, staged?.Guess?.Confidence, parent?.Mode, parent?.Kind,
            parent?.Name ?? parent?.Draft?.Name);
    }
}
