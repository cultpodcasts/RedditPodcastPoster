using FluentAssertions;
using RedditPodcastPoster.AbcListen.Matching;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.Models.Podcasts;
using RedditPodcastPoster.PodcastServices.Abstractions.Streaming;

namespace RedditPodcastPoster.AbcListen.Tests.BusinessRules;

/// <summary>#2159: ABC listen episode pages are links a curator can attach.</summary>
public class AbcListenUrlMatcherRules
{
    private readonly DomainTestFixture _fixture = new();

    private Uri EpisodeUrl(string suffix = "") => new(
        $"https://www.abc.net.au/listen/programs/{_fixture.CreateYouTubeId()}/{_fixture.CreateYouTubeId()}/{_fixture.Create<uint>()}{suffix}");

    [Fact(DisplayName = "An ABC listen episode page is a submit link and resolves to the abcListen key.")]
    public void episode_page_is_recognised()
    {
        // Arrange
        var url = EpisodeUrl();

        // Act
        var submit = AbcListenUrlMatcher.IsSubmitUrl(url);
        var key = StreamingServiceCatalog.TryResolveKey(url);

        // Assert
        submit.Should().BeTrue();
        key.Should().Be(StreamingServiceWire.ToKey(StreamingService.AbcListen));
    }

    [Theory(DisplayName = "Other abc.net.au pages and lookalike hosts are not ABC listen links.")]
    [InlineData("https://www.abc.net.au/news/2026-01-01/story/100000000")]
    [InlineData("https://www.abc.net.au/listen/programs/somebriefing")]
    [InlineData("https://www.abc.net.au/listen/programs/somebriefing/episode/not-a-number")]
    [InlineData("https://iview.abc.net.au/video/AB1234C001S00")]
    [InlineData("https://abc.net.au.example.com/listen/programs/a/b/1")]
    public void other_pages_are_refused(string address)
    {
        // Arrange
        var url = new Uri(address);

        // Act
        var submit = AbcListenUrlMatcher.IsSubmitUrl(url);

        // Assert
        submit.Should().BeFalse();
        StreamingServiceCatalog.TryResolveKey(url)
            .Should().NotBe(StreamingServiceWire.ToKey(StreamingService.AbcListen));
    }

    [Fact(DisplayName = "A shared link's tracking query and fragment are not stored.")]
    public void query_and_fragment_are_dropped()
    {
        // Arrange
        var url = EpisodeUrl();

        // Act
        var stored = AbcListenUrlMatcher.Canonicalize(new Uri($"{url}?utm_source=share#top"));

        // Assert
        stored.Should().Be(url);
    }
}
