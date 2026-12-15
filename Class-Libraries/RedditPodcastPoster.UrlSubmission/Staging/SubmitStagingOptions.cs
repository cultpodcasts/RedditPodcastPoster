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
}
