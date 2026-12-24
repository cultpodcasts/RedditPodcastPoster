using FluentAssertions;
using Moq;
using Moq.AutoMock;
using RedditPodcastPoster.EpisodeLookup.Existence;
using RedditPodcastPoster.Models.Podcasts;
using RedditPodcastPoster.PodcastServices.Abstractions.Exceptions;
using RedditPodcastPoster.PodcastServices.Abstractions.Models;
using RedditPodcastPoster.PodcastServices.Spotify.Client;
using RedditPodcastPoster.PodcastServices.Spotify.Resolvers;
using SpotifyAPI.Web;
using Xunit;

namespace RedditPodcastPoster.PodcastServices.Spotify.Tests.BusinessRules;

/// <summary>#1935: Spotify's direct fetch, read as "does this episode still exist".</summary>
public class SpotifyEpisodeExistenceSourceRules
{
    private readonly AutoMocker _mocker = new();
    private readonly string _id = Guid.NewGuid().ToString("N");

    private void GivenFetch(Func<IndexingContext, Task<FullEpisode?>> answer) =>
        _mocker.GetMock<ISpotifyClientWrapper>()
            .Setup(x => x.GetFullEpisode(
                _id, It.IsAny<EpisodeRequest>(), It.IsAny<IndexingContext>(), It.IsAny<CancellationToken>()))
            .Returns((string _, EpisodeRequest _, IndexingContext context, CancellationToken _) => answer(context));

    private Task<CatalogueExistenceResult> Exists() =>
        _mocker.CreateInstance<SpotifyEpisodeExistenceSource>().Exists(_id, CancellationToken.None);

    [Fact(DisplayName = "An episode Spotify returns is found, whether or not it can be played.")]
    public async Task returned_episode_is_found()
    {
        // Arrange
        GivenFetch(_ => Task.FromResult<FullEpisode?>(new FullEpisode { Id = _id }));

        // Act
        var result = await Exists();

        // Assert
        result.State.Should().Be(CatalogueExistence.Found);
    }

    [Fact(DisplayName = "An id Spotify says does not exist is not-found.")]
    public async Task unknown_id_is_not_found()
    {
        // Arrange
        GivenFetch(_ => throw new EpisodeNotFoundException(_id, Service.Spotify));

        // Act
        var result = await Exists();

        // Assert
        result.State.Should().Be(CatalogueExistence.NotFound);
    }

    [Fact(DisplayName = "A failed Spotify fetch is an error, never not-found.")]
    public async Task failed_fetch_is_an_error()
    {
        // Arrange
        GivenFetch(_ => Task.FromResult<FullEpisode?>(null));

        // Act
        var result = await Exists();

        // Assert
        result.State.Should().Be(CatalogueExistence.Error);
    }

    [Fact(DisplayName = "A Spotify fetch refused for rate is reported as rate limited, so the caller stops asking.")]
    public async Task rate_limit_is_reported()
    {
        // Arrange
        GivenFetch(context =>
        {
            context.SkipSpotifyUrlResolving = true;
            return Task.FromResult<FullEpisode?>(null);
        });

        // Act
        var result = await Exists();

        // Assert
        result.State.Should().Be(CatalogueExistence.RateLimited);
    }

    [Fact(DisplayName = "The existence check makes the one direct fetch and no other Spotify call.")]
    public async Task only_the_direct_fetch_is_made()
    {
        // Arrange
        GivenFetch(_ => throw new EpisodeNotFoundException(_id, Service.Spotify));

        // Act
        await Exists();

        // Assert
        _mocker.GetMock<ISpotifyClientWrapper>().Invocations.Should().ContainSingle()
            .Which.Method.Name.Should().Be(nameof(ISpotifyClientWrapper.GetFullEpisode));
    }
}
