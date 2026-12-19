using System.Linq.Expressions;
using FluentAssertions;
using Moq;
using Moq.AutoMock;
using RedditPodcastPoster.Catalogue.Authority;
using RedditPodcastPoster.Models.Catalogue;
using RedditPodcastPoster.Models.Discovery;
using RedditPodcastPoster.Models.Films;
using RedditPodcastPoster.Models.News;
using RedditPodcastPoster.Models.Podcasts;
using RedditPodcastPoster.Models.TvShows;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using RedditPodcastPoster.Tmdb.Clients;
using RedditPodcastPoster.Tmdb.Models;
using RedditPodcastPoster.UrlSubmission.Categorisation;
using RedditPodcastPoster.UrlSubmission.Models;
using RedditPodcastPoster.UrlSubmission.Services;
using Xunit;

namespace RedditPodcastPoster.UrlSubmission.Tests.BusinessRules.UrlSubmission;

/// <summary>
/// #1872: #1873 / #1907 offered an existing film only for results owned by a news organisation, news show or TV show.
/// A podcast-owned result (Real Stories, Manic) is covered only when the curator flags the podcast
/// <c>carriesFilms</c>. Suggestion only: the curator still selects <c>catalogue:film:&lt;id&gt;</c>.
/// </summary>
public class DiscoveryKindSuggesterPodcastCarriesFilmsRules
{
    private const string ShowId = "podcastSpotifyShow";

    [Fact(DisplayName =
        "SuggestAsync offers an existing film on an exact title match for a result of a podcast flagged carriesFilms, because #1907 only covered news, news-show and TV-owned results (Manic on Real Stories, #1872).")]
    public async Task flagged_podcast_exact_title_offers_the_film()
    {
        // Arrange
        var mocker = Setup(carriesFilms: true, out var films);
        var film = new Film("Manic") { Id = Guid.NewGuid(), Length = TimeSpan.FromMinutes(90) };
        film.SetRelease(CatalogueRelease.FromYear(2017));
        films.Setup(x => x.GetAll()).Returns(new[] { film }.ToAsyncEnumerable());
        var suggester = mocker.CreateInstance<DiscoveryKindSuggester>();

        // Act
        var hold = await suggester.SuggestAsync(Result("Manic"));

        // Assert
        hold.Should().NotBeNull();
        hold!.Target.Should().Be("film");
        hold.Candidates.Should().ContainSingle().Which.Key.Should().Be(DiscoveryKindKeys.Film(film.Id));
        mocker.GetMock<ITmdbClient>().Verify(
            x => x.SearchMoviesAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact(DisplayName =
        "SuggestAsync offers no film for a result of a podcast that is not flagged carriesFilms, because the curator opts a podcast in and an unflagged podcast stays an ordinary episode source.")]
    public async Task unflagged_podcast_never_offers_a_film()
    {
        // Arrange
        var mocker = Setup(carriesFilms: null, out var films);
        var film = new Film("Manic") { Id = Guid.NewGuid(), Length = TimeSpan.FromMinutes(90) };
        films.Setup(x => x.GetAll()).Returns(new[] { film }.ToAsyncEnumerable());
        var suggester = mocker.CreateInstance<DiscoveryKindSuggester>();

        // Act
        var hold = await suggester.SuggestAsync(Result("Manic"));

        // Assert
        hold.Should().BeNull();
    }

    [Fact(DisplayName =
        "SuggestAsync offers no film for a flagged podcast when no film's title equals the result title, because only an exact normalised title counts and a flagged podcast with no matching film has nothing to offer.")]
    public async Task flagged_podcast_without_a_matching_film_offers_none()
    {
        // Arrange
        var mocker = Setup(carriesFilms: true, out var films);
        var film = new Film("Fe") { Id = Guid.NewGuid() };
        films.Setup(x => x.GetAll()).Returns(new[] { film }.ToAsyncEnumerable());
        var suggester = mocker.CreateInstance<DiscoveryKindSuggester>();

        // Act
        var hold = await suggester.SuggestAsync(Result("Faith"));

        // Assert
        hold.Should().BeNull();
    }

    [Fact(DisplayName =
        "SuggestAsync gives a flagged podcast only a hold of candidates and never selects one, because the curator must choose the film through kindDecisions and selectedKindKeys (never auto-attach).")]
    public async Task flagged_podcast_suggestion_is_not_pre_selected()
    {
        // Arrange
        var mocker = Setup(carriesFilms: true, out var films);
        var film = new Film("Manic") { Id = Guid.NewGuid() };
        films.Setup(x => x.GetAll()).Returns(new[] { film }.ToAsyncEnumerable());
        var suggester = mocker.CreateInstance<DiscoveryKindSuggester>();

        // Act
        var hold = await suggester.SuggestAsync(Result("Manic"));

        // Assert
        hold!.Candidates.Should().OnlyContain(c => c.Kind == CatalogueAuthorityCandidate.FilmKind);
        mocker.GetMock<IFilmRepository>().Verify(x => x.Save(It.IsAny<Film>()), Times.Never);
        mocker.GetMock<IPodcastRepository>().Verify(x => x.Save(It.IsAny<Podcast>()), Times.Never);
    }

    [Fact(DisplayName =
        "SuggestAsync applies the exact-title rules to a flagged podcast, so a longer title that merely contains the film's name is not offered.")]
    public async Task flagged_podcast_contained_title_is_not_offered()
    {
        // Arrange
        var mocker = Setup(carriesFilms: true, out var films);
        var film = new Film("The Manson Massacre") { Id = Guid.NewGuid() };
        films.Setup(x => x.GetAll()).Returns(new[] { film }.ToAsyncEnumerable());
        var suggester = mocker.CreateInstance<DiscoveryKindSuggester>();

        // Act
        var hold = await suggester.SuggestAsync(Result("Revisiting The Manson Massacre tonight"));

        // Assert
        hold.Should().BeNull();
    }

    [Fact(DisplayName =
        "SuggestAsync does not offer a film for a flagged podcast that is removed, because a removed podcast no longer owns the result.")]
    public async Task removed_flagged_podcast_never_offers_a_film()
    {
        // Arrange
        var mocker = Setup(carriesFilms: true, out var films, removed: true);
        var film = new Film("Manic") { Id = Guid.NewGuid() };
        films.Setup(x => x.GetAll()).Returns(new[] { film }.ToAsyncEnumerable());
        var suggester = mocker.CreateInstance<DiscoveryKindSuggester>();

        // Act
        var hold = await suggester.SuggestAsync(Result("Manic"));

        // Assert
        hold.Should().BeNull();
    }

    private static AutoMocker Setup(bool? carriesFilms, out Mock<IFilmRepository> films, bool removed = false)
    {
        var mocker = new AutoMocker();
        mocker.GetMock<ICatalogueParentLookup>()
            .Setup(x => x.FindByOwner(It.IsAny<EpisodeUrlOwnerIds>()))
            .ReturnsAsync((CatalogueParentMatch?)null);
        var podcast = new Podcast
        {
            Id = Guid.NewGuid(),
            Name = "Real Stories",
            SpotifyId = ShowId,
            CarriesFilms = carriesFilms,
            Removed = removed ? true : null
        };
        mocker.GetMock<IPodcastRepository>()
            .Setup(x => x.GetAllBy(It.IsAny<Expression<Func<Podcast, bool>>>()))
            .Returns((Expression<Func<Podcast, bool>> selector) =>
                new[] { podcast }.Where(selector.Compile()).ToAsyncEnumerable());
        mocker.GetMock<ITmdbClient>()
            .Setup(x => x.SearchMoviesAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Array.Empty<TmdbSearchHit>());
        films = mocker.GetMock<IFilmRepository>();
        films.Setup(x => x.GetAll()).Returns(Array.Empty<Film>().ToAsyncEnumerable());
        mocker.GetMock<ITvShowRepository>().Setup(x => x.GetAll())
            .Returns(Array.Empty<TvShow>().ToAsyncEnumerable());
        mocker.GetMock<INewsOrganisationRepository>().Setup(x => x.GetAll())
            .Returns(Array.Empty<NewsOrganisation>().ToAsyncEnumerable());
        return mocker;
    }

    private static DiscoveryResult Result(string title) =>
        new()
        {
            Id = Guid.NewGuid(),
            EpisodeName = title,
            ShowName = "Real Stories",
            Length = TimeSpan.FromMinutes(88),
            Released = DateTime.UtcNow.AddDays(-3),
            SpotifyId = ShowId,
            Urls = new DiscoveryResultUrls
                { Spotify = new Uri("https://open.spotify.com/episode/7dHYrRwhSzlc0FFaMWfOGs") }
        };
}
