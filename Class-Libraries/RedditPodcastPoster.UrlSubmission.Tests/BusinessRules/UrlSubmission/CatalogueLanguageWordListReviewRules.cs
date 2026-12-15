using FluentAssertions;
using RedditPodcastPoster.UrlSubmission.Languages;
using Xunit;

namespace RedditPodcastPoster.UrlSubmission.Tests.BusinessRules.UrlSubmission;

/// <summary>
/// A function-word list is data nobody in this repo can verify, so each new list is flagged for review by a
/// native or fluent reader (#1797). The flag is a registry entry with no reviewer and no date until a named
/// person confirms it; the docs list every list still waiting.
/// </summary>
public class CatalogueLanguageWordListReviewRules
{
    // Lists that were registered before the review rule existed. No reviewer is recorded for them and none is
    // claimed. This set is fixed: a new list is not added here, it gets a review entry.
    private static readonly string[] ListsPredatingTheReviewRule =
    [
        "af", "cs", "cy", "da", "de", "en", "es", "fi", "fil", "fr", "hu", "id", "is", "it", "ms", "nl", "no",
        "pl", "pt", "ro", "sk", "sv", "sw", "tr", "vi"
    ];

    private const string PendingSectionHeading = "### Word lists pending native review";

    private static string RepositoryFile(params string[] segments)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory != null && !File.Exists(Path.Combine(directory.FullName, "RedditPodcastPoster.slnx")))
        {
            directory = directory.Parent;
        }

        directory.Should().NotBeNull("the source tree is needed to read the docs");
        return Path.Combine([directory!.FullName, .. segments]);
    }

    private static string[] PendingCodesListedInDocs()
    {
        var lines = File.ReadAllLines(RepositoryFile("docs", "episode-language.md"));
        var start = Array.FindIndex(lines, line => line.Trim() == PendingSectionHeading);
        start.Should().BeGreaterThanOrEqualTo(0, $"docs/episode-language.md needs a '{PendingSectionHeading}' section");
        return lines
            .Skip(start + 1)
            .TakeWhile(line => !line.StartsWith('#'))
            .Select(line => line.Trim())
            .Where(line => line.StartsWith("- `", StringComparison.Ordinal))
            .Select(line => line[3..line.IndexOf('`', 3)])
            .Order(StringComparer.Ordinal)
            .ToArray();
    }

    [Fact(DisplayName =
        "Every registered list has a review entry or is one of the lists that predate the review rule, and every review entry names a registered list, because a new list must not skip native review.")]
    public void every_list_is_flagged_or_predates_the_rule()
    {
        // Arrange
        var registered = LanguageWordListAnalysis.Registry.Keys;
        var flagged = CatalogueLanguageWordListReviews.ByCode.Keys;

        // Act
        var unflagged = registered.Except(flagged).Except(ListsPredatingTheReviewRule).Order().ToArray();
        var flaggedButUnregistered = flagged.Except(registered).Order().ToArray();
        var grandfatheredButFlagged = flagged.Intersect(ListsPredatingTheReviewRule).Order().ToArray();
        var grandfatheredButUnregistered = ListsPredatingTheReviewRule.Except(registered).Order().ToArray();

        // Assert
        unflagged.Should().BeEmpty("a new list needs a CatalogueLanguageWordListReviews entry");
        flaggedButUnregistered.Should().BeEmpty();
        grandfatheredButFlagged.Should().BeEmpty("a flagged list is not also grandfathered");
        grandfatheredButUnregistered.Should().BeEmpty("the grandfathered set only names registered lists");
    }

    [Fact(DisplayName =
        "A list cannot be marked reviewed without a reviewer name and a date, because a review must say who confirmed the words and when.")]
    public void reviewed_needs_a_name_and_a_date()
    {
        // Arrange
        var date = DateOnly.FromDateTime(DateTime.UtcNow);

        // Act
        var noName = () => WordListReview.ReviewedBy("", date, "ref");
        var blankName = () => WordListReview.ReviewedBy("   ", date, "ref");
        var noDate = () => WordListReview.ReviewedBy("A Reader", default, "ref");
        var noReference = () => WordListReview.ReviewedBy("A Reader", date, " ");
        var reviewed = WordListReview.ReviewedBy("  A Reader  ", date, "ref");

        // Assert
        noName.Should().Throw<ArgumentException>();
        blankName.Should().Throw<ArgumentException>();
        noDate.Should().Throw<ArgumentException>();
        noReference.Should().Throw<ArgumentException>();
        reviewed.Status.Should().Be(WordListReviewStatus.Reviewed);
        reviewed.Reviewer.Should().Be("A Reader");
        reviewed.ReviewedOn.Should().Be(date);
    }

    [Fact(DisplayName =
        "A pending review carries no reviewer and no date, because pending means nobody has confirmed the list.")]
    public void pending_carries_no_reviewer_or_date()
    {
        // Arrange
        // Act
        var pending = WordListReview.Pending("ref");

        // Assert
        pending.Status.Should().Be(WordListReviewStatus.PendingNativeReview);
        pending.Reviewer.Should().BeNull();
        pending.ReviewedOn.Should().BeNull();
    }

    [Fact(DisplayName =
        "Every registered review entry is either pending with no reviewer, or reviewed with a reviewer and a date that is not in the future, because the registry must not claim an unnamed or future review.")]
    public void registered_reviews_are_consistent()
    {
        // Arrange
        var today = DateOnly.FromDateTime(DateTime.UtcNow);

        // Act
        var reviews = CatalogueLanguageWordListReviews.ByCode;

        // Assert
        foreach (var (code, review) in reviews)
        {
            review.Reference.Should().NotBeNullOrWhiteSpace(code);
            if (review.Status == WordListReviewStatus.Reviewed)
            {
                review.Reviewer.Should().NotBeNullOrWhiteSpace(code);
                review.ReviewedOn.Should().NotBeNull(code);
                review.ReviewedOn!.Value.Should().BeOnOrBefore(today, code);
            }
            else
            {
                review.Reviewer.Should().BeNull(code);
                review.ReviewedOn.Should().BeNull(code);
            }
        }
    }

    [Fact(DisplayName =
        "The siSwati list (ss) is pending native review, because the #1796 review recorded that no siSwati reader has confirmed its twelve words.")]
    public void swati_list_is_pending_native_review()
    {
        // Arrange
        var reviews = CatalogueLanguageWordListReviews.ByCode;

        // Act
        var found = reviews.TryGetValue("ss", out var review);

        // Assert
        found.Should().BeTrue();
        review!.Status.Should().Be(WordListReviewStatus.PendingNativeReview);
    }

    [Fact(DisplayName =
        "The docs list exactly the languages whose review is pending, because a reader looking for lists to review must find them in the docs and a reviewed list must leave that section.")]
    public void docs_list_exactly_the_pending_lists()
    {
        // Arrange
        var pendingInCode = CatalogueLanguageWordListReviews.ByCode
            .Where(pair => pair.Value.Status == WordListReviewStatus.PendingNativeReview)
            .Select(pair => pair.Key)
            .Order(StringComparer.Ordinal)
            .ToArray();

        // Act
        var pendingInDocs = PendingCodesListedInDocs();

        // Assert
        pendingInDocs.Should().Equal(pendingInCode);
    }
}
