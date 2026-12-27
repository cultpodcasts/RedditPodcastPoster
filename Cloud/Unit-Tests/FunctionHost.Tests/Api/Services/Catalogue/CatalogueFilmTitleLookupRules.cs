using Api.Dtos;
using Api.Services.Catalogue;
using FluentAssertions;
using Moq;
using Moq.AutoMock;
using RedditPodcastPoster.Catalogue.Authority;
using RedditPodcastPoster.Catalogue.Authority.Imdb;
using RedditPodcastPoster.Catalogue.Identity;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.Tmdb.Models;
using Xunit;

namespace FunctionHost.Tests.Api.Services.Catalogue;

public class CatalogueFilmTitleLookupRules
{
    private readonly DomainTestFixture _fixture = new();
    private readonly AutoMocker _mocker = new();

    [Fact(DisplayName =
        "A film looked up by TMDB id alone is matched with TMDB's title, ids and release, without a title search, " +
        "so the New film dialog can fill in the title (#2121).")]
    public async Task tmdb_id_returns_title()
    {
        // Arrange
        var metadata = Movie(_fixture.CreateTmdbId(), _fixture.CreateTitle());
        TmdbHas(metadata);

        // Act
        var result = await Lookup(new CatalogueIdentityLookupRequest { Kind = "Film", TmdbId = metadata.Id });

        // Assert
        result.Response!.Status.Should().Be(CatalogueIdentityLookupStatus.Matched);
        result.Response.Title.Should().Be(metadata.Title);
        result.Response.Ids!.TmdbId.Should().Be(metadata.Id);
        result.Response.Ids.Release.Should().Be("1981-10-04");
        _mocker.GetMock<ICatalogueIdentityEnricher>().VerifyNoOtherCalls();
    }

    [Fact(DisplayName = "A film looked up by an IMDb id TMDB has is matched with TMDB's title and both ids (#2121).")]
    public async Task imdb_id_known_to_tmdb_returns_title()
    {
        // Arrange
        var imdbId = _fixture.CreateImdbId();
        var metadata = Movie(_fixture.CreateTmdbId(), _fixture.CreateTitle());
        TmdbHas(metadata);

        // Act
        var result = await Lookup(new CatalogueIdentityLookupRequest { Kind = "Film", ImdbId = imdbId });

        // Assert
        result.Response!.Title.Should().Be(metadata.Title);
        result.Response.Ids!.ImdbId.Should().Be(imdbId);
        result.Response.Ids.TmdbId.Should().Be(metadata.Id);
    }

    [Theory(DisplayName =
        "An IMDb id TMDB does not have takes its title from IMDb, with the same film-type rule as creating a film, " +
        "and no TMDB id (#2121).")]
    [InlineData("movie")]
    [InlineData("tvMovie")]
    [InlineData("tvSpecial")]
    [InlineData("short")]
    [InlineData("video")]
    public async Task imdb_only_film_returns_imdb_title(string type)
    {
        // Arrange
        var imdbId = _fixture.CreateImdbId();
        var title = _fixture.CreateTitle();
        ImdbHas(new ImdbSuggestion(imdbId, title, type, 1999, null, null));

        // Act
        var result = await Lookup(new CatalogueIdentityLookupRequest { Kind = "Film", ImdbId = imdbId });

        // Assert
        result.Response!.Status.Should().Be(CatalogueIdentityLookupStatus.Matched);
        result.Response.Title.Should().Be(title);
        result.Response.Ids!.ImdbId.Should().Be(imdbId);
        result.Response.Ids.TmdbId.Should().BeNull();
        result.Response.Ids.Release.Should().Be("1999");
    }

    [Theory(DisplayName =
        "An IMDb id that is not a film, or that neither TMDB nor IMDb returns, is no match and gives no title (#2121).")]
    [InlineData("tvSeries")]
    [InlineData(null)]
    public async Task non_film_or_unknown_is_no_match(string? type)
    {
        // Arrange
        var imdbId = _fixture.CreateImdbId();
        _mocker.GetMock<IImdbSuggestionClient>()
            .Setup(x => x.SuggestAsync(imdbId, It.IsAny<CancellationToken>()))
            .ReturnsAsync([]);
        if (type != null)
        {
            ImdbHas(new ImdbSuggestion(imdbId, _fixture.CreateTitle(), type, 1999, null, null));
        }

        // Act
        var result = await Lookup(new CatalogueIdentityLookupRequest { Kind = "Film", ImdbId = imdbId });

        // Assert
        result.Response!.Status.Should().Be(CatalogueIdentityLookupStatus.NoMatch);
        result.Response.Title.Should().BeNull();
    }

    [Fact(DisplayName = "A failed TMDB read is reported as unavailable, never as no match (#2121).")]
    public async Task tmdb_failure_is_not_no_match()
    {
        // Arrange
        _mocker.GetMock<IIdentityMetadataEnricher>()
            .Setup(x => x.ReadFilmAsync(It.IsAny<int?>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new HttpRequestException("synthetic"));

        // Act
        var result = await Lookup(
            new CatalogueIdentityLookupRequest { Kind = "Film", ImdbId = _fixture.CreateImdbId() });

        // Assert
        result.Status.Should().Be(CatalogueIdentityLookupServiceStatus.Unavailable);
        result.Response.Should().BeNull();
    }

    [Theory(DisplayName =
        "A request with both ids, a malformed id, or neither an id nor a title is refused; only a film may leave out " +
        "the title (#2121).")]
    [InlineData("Film", "tt0000001", 5, null)]
    [InlineData("Film", "nm0000001", null, null)]
    [InlineData("Film", null, 0, null)]
    [InlineData("Film", null, null, null)]
    [InlineData("TvShow", "tt0000001", null, null)]
    public async Task bad_requests(string kind, string? imdbId, int? tmdbId, string? title)
    {
        // Arrange
        var request = new CatalogueIdentityLookupRequest
        {
            Kind = kind, ImdbId = imdbId, TmdbId = tmdbId, Title = title
        };

        // Act
        var result = await Lookup(request);

        // Assert
        result.Status.Should().Be(CatalogueIdentityLookupServiceStatus.BadRequest);
    }

    private Task<CatalogueIdentityLookupServiceResult> Lookup(CatalogueIdentityLookupRequest request)
    {
        return _mocker.CreateInstance<CatalogueIdentityLookupService>().LookupAsync(request);
    }

    private static TmdbMovieMetadata Movie(int id, string title) =>
        new(id, title, null, null, null, new DateOnly(1981, 10, 4), null, []);

    private void TmdbHas(TmdbMovieMetadata metadata) =>
        _mocker.GetMock<IIdentityMetadataEnricher>()
            .Setup(x => x.ReadFilmAsync(It.IsAny<int?>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(metadata);

    private void ImdbHas(ImdbSuggestion suggestion) =>
        _mocker.GetMock<IImdbSuggestionClient>()
            .Setup(x => x.SuggestAsync(suggestion.ImdbId, It.IsAny<CancellationToken>()))
            .ReturnsAsync([suggestion]);
}
