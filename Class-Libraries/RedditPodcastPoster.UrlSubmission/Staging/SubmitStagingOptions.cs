namespace RedditPodcastPoster.UrlSubmission.Staging;

/// <summary>
/// Gates staged submits (#1211 / S6). Off by default: with it off <see cref="IStagedSubmissionService.Stage"/> runs
/// today's immediate submit unchanged. Bound from the <c>submitStaging</c> section (app setting <c>submitStaging__Enabled</c>).
/// </summary>
public sealed class SubmitStagingOptions
{
    public const string SectionName = "submitStaging";

    public bool Enabled { get; set; }
}
