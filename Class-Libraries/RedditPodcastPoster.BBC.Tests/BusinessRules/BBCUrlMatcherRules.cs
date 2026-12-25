using FluentAssertions;
using RedditPodcastPoster.BBC.Matching;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;

namespace RedditPodcastPoster.BBC.Tests.BusinessRules;

public class BbcUrlMatcherRules
{
    private readonly DomainTestFixture _fixture = new();

    [Fact(DisplayName =
        "A BBC Sounds play URL is a submit URL, so submit can ingest it without a Spotify/Apple/YouTube identity.")]
    public void sounds_play_url_is_submit_url()
    {
        // Arrange
        var url = new Uri($"https://www.bbc.co.uk/sounds/play/{_fixture.CreateYouTubeId()}");

        // Act
        var matches = BBCUrlMatcher.IsSubmitUrl(url);

        // Assert
        matches.Should().BeTrue();
        BBCUrlMatcher.IsSoundsPlayUrl(url).Should().BeTrue();
        BBCUrlMatcher.IsBBCUrl(url).Should().BeTrue();
    }

    [Fact(DisplayName =
        "A BBC iPlayer episode URL is a submit URL, so submit can ingest a watch page the same way as Sounds.")]
    public void iplayer_episode_url_is_submit_url()
    {
        // Arrange
        var url = new Uri($"https://www.bbc.co.uk/iplayer/episode/{_fixture.CreateYouTubeId()}");

        // Act
        var matches = BBCUrlMatcher.IsSubmitUrl(url);

        // Assert
        matches.Should().BeTrue();
        BBCUrlMatcher.IsIplayerEpisodeUrl(url).Should().BeTrue();
    }

    [Fact(DisplayName =
        "A Sounds play path on a host that only contains bbc.co.uk as a substring is not a Sounds play URL, " +
        "because the host must be bbc.co.uk or a subdomain.")]
    public void host_that_contains_bbc_co_uk_as_a_substring_is_not_sounds_play()
    {
        // Arrange
        var url = new Uri($"https://evilbbc.co.uk/sounds/play/{_fixture.CreateYouTubeId()}");

        // Act
        var matches = BBCUrlMatcher.IsSoundsPlayUrl(url);

        // Assert
        matches.Should().BeFalse();
        BBCUrlMatcher.IsBBCUrl(url).Should().BeFalse();
    }

    [Fact(DisplayName =
        "A BBC host URL that is not Sounds play or iPlayer episode is not a submit URL, " +
        "so news and other BBC pages are not ingested.")]
    public void bbc_news_path_is_not_submit_url()
    {
        // Arrange
        var url = new Uri($"https://www.bbc.co.uk/news/{_fixture.CreateYouTubeId()}");

        // Act
        var matches = BBCUrlMatcher.IsSubmitUrl(url);

        // Assert
        matches.Should().BeFalse();
        BBCUrlMatcher.IsBBCUrl(url).Should().BeTrue();
    }

    [Theory(DisplayName = "bbc.co.uk, bbc.com and their subdomains are BBC URLs.")]
    [InlineData("bbc.co.uk")]
    [InlineData("www.bbc.co.uk")]
    [InlineData("WWW.BBC.COM")]
    [InlineData("news.bbc.co.uk")]
    public void bbc_hosts_and_subdomains_match(string host)
    {
        // Arrange
        var url = new Uri($"https://{host}/details/{_fixture.CreateYouTubeId()}");

        // Act
        var matches = BBCUrlMatcher.IsBBCUrl(url);

        // Assert
        matches.Should().BeTrue();
    }

    [Theory(DisplayName = "A host that only contains a BBC domain name is not a BBC URL.")]
    [InlineData("evilbbc.co.uk")]
    [InlineData("bbc.co.uk.example.test")]
    [InlineData("bbc.com.example.test")]
    [InlineData("notbbc.com")]
    public void other_hosts_do_not_match(string host)
    {
        // Arrange
        var url = new Uri($"https://{host}/details/{_fixture.CreateYouTubeId()}");

        // Act
        var matches = BBCUrlMatcher.IsBBCUrl(url);

        // Assert
        matches.Should().BeFalse();
    }
}
