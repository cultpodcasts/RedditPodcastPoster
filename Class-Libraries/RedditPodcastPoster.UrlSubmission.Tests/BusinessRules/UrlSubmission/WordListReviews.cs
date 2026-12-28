using RedditPodcastPoster.UrlSubmission.Languages;

namespace RedditPodcastPoster.UrlSubmission.Tests.BusinessRules.UrlSubmission;

internal enum WordListReviewStatus
{
    /// <summary>The words were written without a native or fluent reader and nobody has confirmed them.</summary>
    PendingNativeReview,

    /// <summary>A named reader confirmed spelling and that the words are common.</summary>
    Reviewed
}

/// <summary>
/// Whether a <see cref="CatalogueLanguageDetector.LatinWords"/> list has been confirmed by a native or
/// fluent reader (#1797). A list can only be marked reviewed with a reviewer name and a date, so a review
/// cannot be claimed without saying who did it and when. Test-project metadata on purpose: nothing in production
/// reads it, so it does not ship in the Function assemblies (review of PR #1814); move it if a consumer appears.
/// </summary>
internal sealed record WordListReview
{
    private WordListReview(WordListReviewStatus status, string? reviewer, DateOnly? reviewedOn, string reference)
    {
        Status = status;
        Reviewer = reviewer;
        ReviewedOn = reviewedOn;
        Reference = reference;
    }

    public WordListReviewStatus Status { get; }

    public string? Reviewer { get; }

    public DateOnly? ReviewedOn { get; }

    /// <summary>Where the review was asked for or done, for example an issue or pull request.</summary>
    public string Reference { get; }

    public static WordListReview Pending(string reference)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reference);
        return new WordListReview(WordListReviewStatus.PendingNativeReview, null, null, reference);
    }

    public static WordListReview ReviewedBy(string reviewer, DateOnly reviewedOn, string reference)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reviewer);
        ArgumentException.ThrowIfNullOrWhiteSpace(reference);
        if (reviewedOn == default)
        {
            throw new ArgumentException("A review needs the date it was done.", nameof(reviewedOn));
        }

        return new WordListReview(WordListReviewStatus.Reviewed, reviewer.Trim(), reviewedOn, reference);
    }
}

/// <summary>
/// Review state of each word list that needs one. A language registered in
/// <see cref="CatalogueLanguageDetector.LatinWords"/> must either appear here or be in the harness's
/// fixed list of lists that predate the review rule (see docs/episode-language.md, "Adding a detector word list").
/// </summary>
internal static class CatalogueLanguageWordListReviews
{
    internal static readonly IReadOnlyDictionary<string, WordListReview> ByCode =
        new Dictionary<string, WordListReview>(StringComparer.Ordinal)
        {
            // Raised in the #1796 review: the twelve words were written without a siSwati reader.
            ["ss"] = WordListReview.Pending("#1796 (PR #1799)"),
            // Derived by an agent from Wikipedia word counts, on Jon's instruction of 24 Dec 2026.
            ["nr"] = WordListReview.Pending("#1797"),
            ["st"] = WordListReview.Pending("#1797"),
            ["tn"] = WordListReview.Pending("#1797"),
            ["ts"] = WordListReview.Pending("#1797"),
            ["ve"] = WordListReview.Pending("#1797"),
            ["nso"] = WordListReview.Pending("#1797")
        };
}
