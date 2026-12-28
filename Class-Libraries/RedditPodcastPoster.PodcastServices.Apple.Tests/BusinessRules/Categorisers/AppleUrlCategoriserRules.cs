using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Moq.AutoMock;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.PodcastServices.Abstractions;
using RedditPodcastPoster.PodcastServices.Abstractions.Models;
using RedditPodcastPoster.PodcastServices.Apple.Categorisers;
using RedditPodcastPoster.PodcastServices.Apple.Models;
using RedditPodcastPoster.PodcastServices.Apple.Resolvers;

namespace RedditPodcastPoster.PodcastServices.Apple.Tests.BusinessRules.Categorisers;

/// <summary>
/// MatchOtherServices Apple resolution must still look up Apple while a positive YouTube publishing delay
/// is running for a YouTube-authority podcast, because the audio went out <c>release - offset</c> (#1375).
/// </summary>
public class AppleUrlCategoriserRules
{
    private readonly DomainTestFixture _fixture = new();
    private readonly AutoMocker _mocker = new();

    public AppleUrlCategoriserRules()
    {
        _mocker.Use<ILogger<AppleUrlCategoriser>>(NullLogger<AppleUrlCategoriser>.Instance);
    }

    [Fact(DisplayName =
        "When a YouTube-authority podcast is still inside the positive publishing delay and the criteria come from YouTube, " +
        "Resolve still calls FindEpisode with Released = criteria release - offset " +
        "because a positive delay means the Apple audio was released before the YouTube video (#1375).")]
    public async Task Resolve_queries_apple_inside_positive_youtube_publishing_delay()
    {
        // Arrange
        var delay = TimeSpan.FromDays(7);
        var podcast = _fixture.CreateYouTubeReleaseAuthorityPodcast(
            _fixture.CreateYouTubeChannelId(),
            delay.Ticks,
            _fixture.CreateSpotifyId());
        podcast.AppleId = _fixture.CreateAppleId();
        var criteria = new PodcastServiceSearchCriteria(
            ShowName: podcast.Name,
            ShowDescription: _fixture.CreateTitle(),
            Publisher: _fixture.CreateTitle(),
            EpisodeTitle: _fixture.CreateTitle(),
            EpisodeDescription: _fixture.CreateTitle(),
            Release: DomainTestFixture.UtcToday,
            Duration: TimeSpan.FromMinutes(60))
        {
            SourceAuthority = Service.YouTube
        };
        _mocker.GetMock<IApplePodcastResolver>()
            .Setup(x => x.FindPodcast(It.IsAny<FindApplePodcastRequest>()))
            .ReturnsAsync(new iTunesSearch.Library.Models.Podcast
            {
                Id = podcast.AppleId.Value,
                Name = podcast.Name
            });
        var requests = new List<FindAppleEpisodeRequest>();
        var episodeResolver = _mocker.GetMock<IAppleEpisodeResolver>();
        episodeResolver
            .Setup(x => x.FindEpisode(
                It.IsAny<FindAppleEpisodeRequest>(),
                It.IsAny<IndexingContext>(),
                It.IsAny<Func<AppleEpisode, bool>?>(),
                It.IsAny<CancellationToken>()))
            .Callback<FindAppleEpisodeRequest, IndexingContext, Func<AppleEpisode, bool>?, CancellationToken>(
                (request, _, _, _) => requests.Add(request))
            .ReturnsAsync((AppleEpisode?)null);
        var sut = _mocker.CreateInstance<AppleUrlCategoriser>();

        // Act
        var result = await sut.Resolve(criteria, podcast, new IndexingContext());

        // Assert
        result.Should().BeNull();
        episodeResolver.Verify(
            x => x.FindEpisode(
                It.IsAny<FindAppleEpisodeRequest>(),
                It.IsAny<IndexingContext>(),
                It.IsAny<Func<AppleEpisode, bool>?>(),
                It.IsAny<CancellationToken>()),
            Times.AtLeastOnce);
        requests.Should().NotBeEmpty();
        requests[0].Released.Should().Be(criteria.Release - delay);
    }

    private PodcastServiceSearchCriteria SpotifyCriteria(string showName, string publisher) =>
        new(
            ShowName: showName,
            ShowDescription: _fixture.CreateTitle(),
            Publisher: publisher,
            EpisodeTitle: "The Zizians: Inside a trans death cult",
            EpisodeDescription: _fixture.CreateTitle(),
            Release: DomainTestFixture.UtcToday,
            Duration: TimeSpan.FromMinutes(60))
        {
            SourceAuthority = Service.Spotify
        };

    private static AppleEpisode AppleEpisodeFor(long id) =>
        new(id, "The Zizians: Inside a trans death cult", DomainTestFixture.UtcToday,
            TimeSpan.FromMinutes(60), new Uri("https://podcasts.apple.com/us/podcast/x/id1504029211?i=" + id), string.Empty,
            false);

    [Fact(DisplayName =
        "A Spotify-sourced Apple lookup for a podcast with no stored Apple id retries the Spotify show name " +
        "when the stored podcast name finds no Apple show (#1980)")]
    public async Task Resolve_retries_spotify_show_name_when_stored_name_finds_no_apple_show()
    {
        // Arrange
        var podcast = _fixture.CreateYouTubeReleaseAuthorityPodcast(
            _fixture.CreateYouTubeChannelId(), TimeSpan.Zero.Ticks, _fixture.CreateSpotifyId());
        podcast.AppleId = null;
        podcast.Name = "Channel Title";
        var criteria = SpotifyCriteria("The Zizians", "Some Publisher");
        const long showId = 1504029211;
        _mocker.GetMock<IApplePodcastResolver>()
            .Setup(x => x.FindPodcast(It.Is<FindApplePodcastRequest>(r => r.PodcastName == "Channel Title")))
            .ReturnsAsync((iTunesSearch.Library.Models.Podcast?)null);
        _mocker.GetMock<IApplePodcastResolver>()
            .Setup(x => x.FindPodcast(It.Is<FindApplePodcastRequest>(r => r.PodcastName == "The Zizians")))
            .ReturnsAsync(new iTunesSearch.Library.Models.Podcast {Id = showId, Name = "The Zizians"});
        _mocker.GetMock<IAppleEpisodeResolver>()
            .Setup(x => x.FindEpisode(
                It.IsAny<FindAppleEpisodeRequest>(),
                It.IsAny<IndexingContext>(),
                It.IsAny<Func<AppleEpisode, bool>?>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(AppleEpisodeFor(1000808628702));
        var sut = _mocker.CreateInstance<AppleUrlCategoriser>();

        // Act
        var result = await sut.Resolve(criteria, podcast, new IndexingContext());

        // Assert
        result.Should().NotBeNull();
        result!.EpisodeId.Should().Be(1000808628702);
        result.ShowId.Should().Be(showId);
        podcast.AppleId.Should().BeNull("the enricher stores it, and saves the podcast, once an episode has matched");
    }

    [Fact(DisplayName =
        "A Spotify-sourced Apple lookup attaches nothing and does not throw when neither the stored podcast name " +
        "nor the Spotify show name finds an Apple show (#1980)")]
    public async Task Resolve_does_not_attach_when_neither_name_finds_an_apple_show()
    {
        // Arrange
        var podcast = _fixture.CreateYouTubeReleaseAuthorityPodcast(
            _fixture.CreateYouTubeChannelId(), TimeSpan.Zero.Ticks, _fixture.CreateSpotifyId());
        podcast.AppleId = null;
        podcast.Name = "Channel Title";
        var criteria = SpotifyCriteria("The Zizians", "Some Publisher");
        _mocker.GetMock<IApplePodcastResolver>()
            .Setup(x => x.FindPodcast(It.IsAny<FindApplePodcastRequest>()))
            .ReturnsAsync((iTunesSearch.Library.Models.Podcast?)null);
        var sut = _mocker.CreateInstance<AppleUrlCategoriser>();

        // Act
        var result = await sut.Resolve(criteria, podcast, new IndexingContext());

        // Assert
        result.Should().BeNull();
        podcast.AppleId.Should().BeNull();
        _mocker.GetMock<IApplePodcastResolver>().Verify(
            x => x.FindPodcast(It.IsAny<FindApplePodcastRequest>()), Times.Exactly(2));
        _mocker.GetMock<IAppleEpisodeResolver>().Verify(
            x => x.FindEpisode(
                It.IsAny<FindAppleEpisodeRequest>(),
                It.IsAny<IndexingContext>(),
                It.IsAny<Func<AppleEpisode, bool>?>(),
                It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact(DisplayName =
        "A Spotify-sourced Apple lookup for a podcast with a stored Apple id that resolves does not search again " +
        "by the Spotify show name (#1980)")]
    public async Task Resolve_does_not_retry_when_stored_apple_id_finds_the_show()
    {
        // Arrange
        var podcast = _fixture.CreateYouTubeReleaseAuthorityPodcast(
            _fixture.CreateYouTubeChannelId(), TimeSpan.Zero.Ticks, _fixture.CreateSpotifyId());
        podcast.AppleId = _fixture.CreateAppleId();
        podcast.Name = "Channel Title";
        var criteria = SpotifyCriteria("The Zizians", "Some Publisher");
        _mocker.GetMock<IApplePodcastResolver>()
            .Setup(x => x.FindPodcast(It.Is<FindApplePodcastRequest>(r => r.PodcastAppleId == podcast.AppleId)))
            .ReturnsAsync(new iTunesSearch.Library.Models.Podcast {Id = podcast.AppleId.Value, Name = "Channel Title"});
        _mocker.GetMock<IAppleEpisodeResolver>()
            .Setup(x => x.FindEpisode(
                It.IsAny<FindAppleEpisodeRequest>(),
                It.IsAny<IndexingContext>(),
                It.IsAny<Func<AppleEpisode, bool>?>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(AppleEpisodeFor(1000808628702));
        var sut = _mocker.CreateInstance<AppleUrlCategoriser>();

        // Act
        var result = await sut.Resolve(criteria, podcast, new IndexingContext());

        // Assert
        result.Should().NotBeNull();
        _mocker.GetMock<IApplePodcastResolver>().Verify(
            x => x.FindPodcast(It.IsAny<FindApplePodcastRequest>()), Times.Once);
    }

    [Fact(DisplayName =
        "A show found only by the retry is not tied to the podcast when none of its episodes matches (#1982).")]
    public async Task Resolve_leaves_no_apple_id_when_the_retried_show_has_no_match()
    {
        // Arrange
        var podcast = _fixture.CreateYouTubeReleaseAuthorityPodcast(
            _fixture.CreateYouTubeChannelId(), TimeSpan.Zero.Ticks, _fixture.CreateSpotifyId());
        podcast.AppleId = null;
        var criteria = SpotifyCriteria(_fixture.CreateTitle(), _fixture.CreateTitle());
        _mocker.GetMock<IApplePodcastResolver>()
            .Setup(x => x.FindPodcast(It.Is<FindApplePodcastRequest>(r => r.PodcastName == criteria.ShowName)))
            .ReturnsAsync(new iTunesSearch.Library.Models.Podcast {Id = _fixture.CreateAppleId(), Name = criteria.ShowName});
        var sut = _mocker.CreateInstance<AppleUrlCategoriser>();

        // Act
        var result = await sut.Resolve(criteria, podcast, new IndexingContext());

        // Assert
        result.Should().BeNull();
        podcast.AppleId.Should().BeNull();
    }

    [Fact(DisplayName =
        "A podcast whose stored Apple id finds nothing is not retried by show name, because a failed lookup must not " +
        "move it to another show (#1982).")]
    public async Task Resolve_does_not_retry_when_a_stored_apple_id_lookup_fails()
    {
        // Arrange
        var podcast = _fixture.CreateYouTubeReleaseAuthorityPodcast(
            _fixture.CreateYouTubeChannelId(), TimeSpan.Zero.Ticks, _fixture.CreateSpotifyId());
        podcast.AppleId = _fixture.CreateAppleId();
        var criteria = SpotifyCriteria(_fixture.CreateTitle(), _fixture.CreateTitle());
        var sut = _mocker.CreateInstance<AppleUrlCategoriser>();

        // Act
        var result = await sut.Resolve(criteria, podcast, new IndexingContext());

        // Assert
        result.Should().BeNull();
        _mocker.GetMock<IApplePodcastResolver>().Verify(
            x => x.FindPodcast(It.IsAny<FindApplePodcastRequest>()), Times.Once);
    }
}
