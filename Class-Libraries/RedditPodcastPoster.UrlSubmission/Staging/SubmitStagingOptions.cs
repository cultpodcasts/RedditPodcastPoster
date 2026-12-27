namespace RedditPodcastPoster.UrlSubmission.Staging;

/// <summary>
/// Gates staged submits (#1211 / S6). Off by default: with it off <see cref="IStagedSubmissionService.Stage"/> runs
/// today's immediate submit unchanged. Bound from the <c>submitStaging</c> section (app setting <c>submitStaging__Enabled</c>).
/// </summary>
public sealed class SubmitStagingOptions
{
    public const string SectionName = "submitStaging";

    public bool Enabled { get; set; }

    /// <summary>
    /// How long a commit may spend attaching the extra stored URLs of an item (#1686), in seconds. No new URL is started
    /// once it has elapsed (an in-flight one finishes), so the commit lease (five minutes) is never outlived by the attach
    /// loop; URLs not reached are reported Failed and can be added later. Default 120.
    /// </summary>
    public int UrlAttachBudgetSeconds { get; set; } = 120;

    /// <summary>
    /// The wall-clock budget of one supervisor bulk approve call (#1802), in seconds, checked before each item. Once it is
    /// spent no further item is started (an in-flight item finishes) and the rest are reported NotAttempted. It sits well
    /// under the HTTP front end limit (about 230 s) because the last item started may run on after the budget. Default 150.
    /// </summary>
    public int BulkApproveBudgetSeconds { get; set; } = 150;
}
