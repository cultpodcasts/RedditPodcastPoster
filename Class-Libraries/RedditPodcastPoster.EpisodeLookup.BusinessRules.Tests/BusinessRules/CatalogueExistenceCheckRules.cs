using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using RedditPodcastPoster.EpisodeLookup.Existence;
using Xunit;

namespace RedditPodcastPoster.EpisodeLookup.BusinessRules.Tests.BusinessRules;

/// <summary>#1935: the exists-by-id use case of the lookup clearing-house.</summary>
public class CatalogueExistenceCheckRules
{
    private sealed class Source(Func<CancellationToken, Task<CatalogueExistenceResult>> answer)
        : ICatalogueExistenceSource
    {
        public List<string> Asked { get; } = [];

        public string Platform => CataloguePlatforms.Spotify;

        public Task<CatalogueExistenceResult> Exists(string episodeId, CancellationToken cancellationToken)
        {
            Asked.Add(episodeId);
            return answer(cancellationToken);
        }
    }

    private static CatalogueExistenceCheck Sut(TimeSpan timeout, params ICatalogueExistenceSource[] sources) =>
        new(sources, new CatalogueRequestGuard(
            TimeProvider.System,
            Options.Create(new EpisodeLookupOptions { RequestTimeout = timeout }),
            NullLogger<CatalogueRequestGuard>.Instance));

    [Theory(DisplayName = "The platform's answer is returned as given, after one fetch of the id asked for.")]
    [InlineData(CatalogueExistence.Found)]
    [InlineData(CatalogueExistence.NotFound)]
    [InlineData(CatalogueExistence.RateLimited)]
    public async Task answer_is_returned_after_one_fetch(CatalogueExistence state)
    {
        // Arrange
        var source = new Source(_ => Task.FromResult(new CatalogueExistenceResult(state)));
        var id = Guid.NewGuid().ToString("N");

        // Act
        var result = await Sut(TimeSpan.FromSeconds(5), source).Check(CataloguePlatforms.Spotify, id);

        // Assert
        result.State.Should().Be(state);
        source.Asked.Should().Equal(id);
    }

    [Fact(DisplayName = "A fetch that outlasts the request guard is an error, never not-found.")]
    public async Task timeout_is_an_error()
    {
        // Arrange
        var source = new Source(async token =>
        {
            await Task.Delay(Timeout.Infinite, token);
            return new CatalogueExistenceResult(CatalogueExistence.NotFound);
        });

        // Act
        var result = await Sut(TimeSpan.FromMilliseconds(50), source)
            .Check(CataloguePlatforms.Spotify, Guid.NewGuid().ToString("N"));

        // Assert
        result.State.Should().Be(CatalogueExistence.Error);
    }

    [Fact(DisplayName = "A fetch that throws is an error, never not-found.")]
    public async Task exception_is_an_error()
    {
        // Arrange
        var source = new Source(_ => throw new HttpRequestException());

        // Act
        var result = await Sut(TimeSpan.FromSeconds(5), source)
            .Check(CataloguePlatforms.Spotify, Guid.NewGuid().ToString("N"));

        // Assert
        result.State.Should().Be(CatalogueExistence.Error);
    }

    [Fact(DisplayName = "A platform with no source is an error, because nothing was asked.")]
    public async Task unsupported_platform_is_an_error()
    {
        // Arrange
        var sut = Sut(TimeSpan.FromSeconds(5));

        // Act
        var result = await sut
            .Check(CataloguePlatforms.Apple, Guid.NewGuid().ToString("N"));

        // Assert
        result.State.Should().Be(CatalogueExistence.Error);
    }
}
