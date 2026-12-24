using AutoFixture;
using FluentAssertions;
using Google.Apis.YouTube.v3.Data;
using Moq;
using Moq.AutoMock;
using RedditPodcastPoster.PodcastServices.Abstractions.Models;
using RedditPodcastPoster.PodcastServices.YouTube.Clients;
using RedditPodcastPoster.PodcastServices.YouTube.Video;
using RedditPodcastPoster.UrlSubmission.Exceptions;
using RedditPodcastPoster.UrlSubmission.Services;
using RedditPodcastPoster.UrlSubmission.Tests.Support;
using Xunit;

namespace RedditPodcastPoster.UrlSubmission.Tests.BusinessRules.UrlSubmission;

/// <summary>Which links can never be resolved, and which failures may pass on a retry (#2066).</summary>
public class UnresolvableLinkRules
{
    private readonly AutoMocker _mocker = new();
    private readonly Fixture _fixture = new();

    public UnresolvableLinkRules()
    {
        _mocker.Use(NonPodcastSubmitAdapterResolverSupport.Create());
    }

    [Theory(DisplayName =
        "A link to an unsupported site, a Spotify show, a YouTube channel or an Apple page with no podcast is " +
        "not a kind of link that can be submitted.")]
    [InlineData("https://example.com/watch/abc")]
    [InlineData("https://open.spotify.com/show/4rOoJ6Egrf8K2IrywzwOMk")]
    [InlineData("https://www.youtube.com/@somechannel")]
    [InlineData("https://podcasts.apple.com/gb/browse")]
    public async Task unsupported_link(string url)
    {
        // Arrange
        var sut = _mocker.CreateInstance<PodcastService>();

        // Act
        var act = () => sut.GetOwnerIds(new Uri(url), new IndexingContext());

        // Assert
        (await act.Should().ThrowAsync<UnsupportedLinkException>()).Which.UserMessage.Should()
            .NotBeNullOrWhiteSpace();
    }

    [Fact(DisplayName = "A video YouTube answers it does not have is not found, which no retry changes.")]
    public async Task missing_video()
    {
        // Arrange
        GivenYouTubeAnswers([]);
        var sut = _mocker.CreateInstance<PodcastService>();

        // Act
        var act = () => sut.GetOwnerIds(VideoUrl(), new IndexingContext());

        // Assert
        await act.Should().ThrowAsync<LinkTargetNotFoundException>();
    }

    [Fact(DisplayName = "When YouTube could not be asked, the video is not reported as missing.")]
    public async Task video_lookup_failure_is_not_permanent()
    {
        // Arrange
        GivenYouTubeAnswers(null);
        var sut = _mocker.CreateInstance<PodcastService>();

        // Act
        var act = () => sut.GetOwnerIds(VideoUrl(), new IndexingContext());

        // Assert
        (await act.Should().ThrowAsync<InvalidOperationException>())
            .Which.Should().NotBeAssignableTo<IUnresolvableLink>();
    }

    private Uri VideoUrl() => new($"https://www.youtube.com/watch?v={_fixture.Create<Guid>():N}"[..43]);

    private void GivenYouTubeAnswers(IList<Video>? videos) =>
        _mocker.GetMock<IYouTubeVideoService>()
            .Setup(x => x.GetVideoContentDetails(
                It.IsAny<IYouTubeServiceWrapper>(),
                It.IsAny<IEnumerable<string>>(),
                It.IsAny<IndexingContext?>(),
                It.IsAny<bool>(),
                It.IsAny<bool>(),
                It.IsAny<bool>()))
            .ReturnsAsync(videos);
}
