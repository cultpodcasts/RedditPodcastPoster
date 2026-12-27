using RedditPodcastPoster.Models.Catalogue;

namespace Api.Services.Podcasts;

/// <summary>Tunables and stable log prefixes of the backlog-confirm job (#1668). App Insights keys off the prefixes.</summary>
public static class BacklogConfirmJobRules
{
    /// <summary>Episodes per batch to start with. Each batch is enriched and saved by one on-demand index run.</summary>
    public const int InitialBatchSize = 50;

    /// <summary>A batch that the on-demand budget cuts off is retried at half the size, never below this.</summary>
    public const int MinimumBatchSize = 1;

    /// <summary>The job stops (Failed, resumable) after this many batch failures in a row.</summary>
    public const int MaxConsecutiveBatchFailures = 5;

    /// <summary>
    /// A Queued or Running job with no write for this long belongs to a worker that died (or never started). A batch is
    /// bounded by the on-demand budget plus its abandon grace and drain (~195 s), and the worker writes before and
    /// after each batch, so a live worker never goes this long without a write. Longer than the queue visibility timeout
    /// (5 min in host.json) so a redelivered message finds the previous worker either fresh or stale, never dropped at the boundary.
    /// </summary>
    public static readonly TimeSpan StaleAfter = TimeSpan.FromMinutes(7);

    /// <summary>
    /// How long a job keeps the preview hand-off it works through, from when it is accepted and again whenever a worker
    /// takes it (the hand-off itself lives 10 minutes).
    /// </summary>
    public static readonly TimeSpan HandoffRetention = TimeSpan.FromHours(2);

    /// <summary>The latest write of the job: its heartbeat, else its start, else when it was accepted.</summary>
    public static DateTime LastActivityUtc(BacklogConfirmJob job) =>
        new[] { job.EnqueuedUtc, job.StartedUtc ?? default, job.LastProgressUtc ?? default }.Max();

    /// <summary>True when a Queued or Running job has had no write for <see cref="StaleAfter"/>.</summary>
    public static bool IsStale(BacklogConfirmJob job, DateTime nowUtc) => nowUtc - LastActivityUtc(job) >= StaleAfter;

    public const string AcceptedMessagePrefix = "BacklogConfirmAccepted";
    public const string BatchPersistedMessagePrefix = "BacklogConfirmBatchPersisted";
    public const string BatchFailedMessagePrefix = "BacklogConfirmBatchFailed";
    public const string JobFailedMessagePrefix = "BacklogConfirmJobFailed";
    public const string JobCompletedMessagePrefix = "BacklogConfirmJobCompleted";
    public const string JobSupersededMessagePrefix = "BacklogConfirmJobSuperseded";
    public const string SearchPushFailedMessagePrefix = "BacklogConfirmSearchPushFailed";

    public const string PreviewExpiredReason =
        "The preview hand-off expired before the job could use it. Count the backlog again and confirm; episodes already saved are not added twice.";

    public const string TimedOutReason =
        "Batches kept running past the on-demand budget even at the smallest size. Progress is kept; confirm again to resume.";

    public const string WorkerStoppedReason =
        "The worker stopped before finishing. Progress is kept; confirm again to resume.";

    public const string NeverStartedReason =
        "The confirm was queued but the worker never started. Confirm again.";

    public const string LeaseHeldReason =
        "Another index of this podcast held its lease. Progress is kept; confirm again to resume.";
}
