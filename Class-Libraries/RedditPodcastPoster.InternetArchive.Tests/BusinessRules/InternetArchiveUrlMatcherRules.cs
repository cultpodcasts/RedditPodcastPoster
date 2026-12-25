using FluentAssertions;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.InternetArchive.Matching;

namespace RedditPodcastPoster.InternetArchive.Tests.BusinessRules;

public class InternetArchiveUrlMatcherRules
{
    private readonly DomainTestFixture _fixture = new();

    [Fact(DisplayName =
        "An Internet Archive details URL is a submit URL, so submit can ingest an archive item.")]
    public void details_url_is_submit_url()
    {
        // Arrange
        var url = new Uri($"https://archive.org/details/{_fixture.CreateYouTubeId()}");

        // Act
        var matches = InternetArchiveUrlMatcher.IsSubmitUrl(url);

        // Assert
        matches.Should().BeTrue();
        InternetArchiveUrlMatcher.IsDetailsUrl(url).Should().BeTrue();
        InternetArchiveUrlMatcher.IsInternetArchiveUrl(url).Should().BeTrue();
    }

    [Fact(DisplayName =
        "An archive.org URL that is not a details item is not a submit URL.")]
    public void search_path_is_not_submit_url()
    {
        // Arrange
        var url = new Uri($"https://archive.org/search?query={_fixture.CreateYouTubeId()}");

        // Act
        var matches = InternetArchiveUrlMatcher.IsSubmitUrl(url);

        // Assert
        matches.Should().BeFalse();
        InternetArchiveUrlMatcher.IsInternetArchiveUrl(url).Should().BeTrue();
    }

    [Theory(DisplayName = "archive.org and its subdomains are Internet Archive URLs.")]
    [InlineData("archive.org")]
    [InlineData("www.archive.org")]
    [InlineData("ARCHIVE.ORG")]
    [InlineData("web.archive.org")]
    public void archive_org_hosts_and_subdomains_match(string host)
    {
        // Arrange
        var url = new Uri($"https://{host}/details/{_fixture.CreateYouTubeId()}");

        // Act
        var matches = InternetArchiveUrlMatcher.IsInternetArchiveUrl(url);

        // Assert
        matches.Should().BeTrue();
    }

    [Theory(DisplayName = "A host that only contains archive.org is not an Internet Archive URL.")]
    [InlineData("evilarchive.org")]
    [InlineData("archive.org.example.test")]
    [InlineData("myarchive.org")]
    public void other_hosts_do_not_match(string host)
    {
        // Arrange
        var url = new Uri($"https://{host}/details/{_fixture.CreateYouTubeId()}");

        // Act
        var matches = InternetArchiveUrlMatcher.IsInternetArchiveUrl(url);

        // Assert
        matches.Should().BeFalse();
    }
}
