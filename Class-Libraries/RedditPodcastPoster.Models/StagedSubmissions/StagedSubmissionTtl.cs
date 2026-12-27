namespace RedditPodcastPoster.Models.StagedSubmissions;

/// <summary>
/// Cosmos per-item TTL for <see cref="StagedSubmission"/> (#1211, Jon 6 Dec 2026): a pending item (Staged,
/// AwaitingSupervisorReview or Committing) lives 14 days from its last write, so Close keeps it resumable for two
/// weeks; a finished item (Committed or Discarded) is kept 7 days for idempotent retries and audit, then purged.
/// </summary>
public static class StagedSubmissionTtl
{
    public const int PendingSeconds = 14 * 24 * 60 * 60;

    public const int FinishedSeconds = 7 * 24 * 60 * 60;

    public static int SecondsFor(StagedSubmissionState state) =>
        state switch
        {
            StagedSubmissionState.Committed or StagedSubmissionState.Discarded => FinishedSeconds,
            _ => PendingSeconds
        };

    /// <summary>States that still hold a URL (a new submit of the same URL finds the existing item).</summary>
    public static bool IsActive(StagedSubmissionState state) =>
        state is StagedSubmissionState.Staged or StagedSubmissionState.AwaitingSupervisorReview
            or StagedSubmissionState.Committing;
}
