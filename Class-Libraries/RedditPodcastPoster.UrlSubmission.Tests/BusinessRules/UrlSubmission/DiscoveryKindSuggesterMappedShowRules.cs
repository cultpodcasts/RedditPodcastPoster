using FluentAssertions;
using Moq;
using Moq.AutoMock;
using RedditPodcastPoster.Catalogue.Authority;
using RedditPodcastPoster.Models.Catalogue;
using RedditPodcastPoster.Models.Discovery;
using RedditPodcastPoster.Models.Films;
using RedditPodcastPoster.Models.News;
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
/// #1873: a discovery result whose show is already mapped to a catalogue parent still gets an existing film offered
/// when the title is an exact match, so the curator can send the kind-select. Suggestion only; never pre-selected.
/// </summary>
public class DiscoveryKindSuggesterMappedShowRules
{
    [Fact(DisplayName =
        "SuggestAsync offers an existing film on a mapped show when the result title equals the film name, because the curator must be able to pick the film (Manic, #1873), and it is only a candidate.")]
    public async Task mapped_show_exact_title_offers_the_film()
    {
        // Arrange
        var mocker = SetupMapped(out var films);
        var film = new Film("Manic") { Id = Guid.NewGuid(), Length = TimeSpan.FromMinutes(90) };
        film.SetRelease(CatalogueRelease.FromYear(2017));
        films.Setup(x => x.GetAll()).Returns(new[] { film }.ToAsyncEnumerable());
        var suggester = mocker.CreateInstance<DiscoveryKindSuggester>();

        // Act
        var hold = await suggester.SuggestAsync(MappedResult("Manic", TimeSpan.FromMinutes(88)));

        // Assert
        hold.Should().NotBeNull();
        hold!.Target.Should().Be("film");
        var candidate = hold.Candidates.Should().ContainSingle().Which;
        candidate.Key.Should().Be(DiscoveryKindKeys.Film(film.Id));
        candidate.Year.Should().Be(2017);
    }

    [Fact(DisplayName =
        "SuggestAsync never searches TMDB or offers TV or news candidates for a mapped show, because the mapped show's own routing stays and only an existing film is added.")]
    public async Task mapped_show_offers_only_catalogue_films()
    {
        // Arrange
        var mocker = SetupMapped(out var films);
        var film = new Film("Manic") { Id = Guid.NewGuid() };
        films.Setup(x => x.GetAll()).Returns(new[] { film }.ToAsyncEnumerable());
        var tvShows = mocker.GetMock<ITvShowRepository>();
        tvShows.Setup(x => x.GetAll()).Returns(new[] { new TvShow("Manic") { Id = Guid.NewGuid() } }.ToAsyncEnumerable());
        var suggester = mocker.CreateInstance<DiscoveryKindSuggester>();

        // Act
        var hold = await suggester.SuggestAsync(MappedResult("Manic", TimeSpan.FromMinutes(88)));

        // Assert
        hold!.Candidates.Should().OnlyContain(c => c.Kind == CatalogueAuthorityCandidate.FilmKind);
        mocker.GetMock<ITmdbClient>().Verify(
            x => x.SearchMoviesAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact(DisplayName =
        "SuggestAsync does not offer the film Fe for an episode titled Faith on a mapped show, because only an exact normalised title counts there (#1497 style mismatch).")]
    public async Task mapped_show_faith_is_not_offered_for_fe()
    {
        // Arrange
        var mocker = SetupMapped(out var films);
        var film = new Film("Fe") { Id = Guid.NewGuid() };
        films.Setup(x => x.GetAll()).Returns(new[] { film }.ToAsyncEnumerable());
        var suggester = mocker.CreateInstance<DiscoveryKindSuggester>();

        // Act
        var hold = await suggester.SuggestAsync(MappedResult("Faith", TimeSpan.FromMinutes(88)));

        // Assert
        hold.Should().BeNull();
    }

    [Fact(DisplayName =
        "SuggestAsync does not offer a film on a mapped show for a longer episode title that merely contains the film's title, because a word-bounded run is too noisy for review and commentary episodes.")]
    public async Task mapped_show_contained_title_is_not_offered()
    {
        // Arrange
        var mocker = SetupMapped(out var films);
        var film = new Film("The Manson Massacre") { Id = Guid.NewGuid() };
        films.Setup(x => x.GetAll()).Returns(new[] { film }.ToAsyncEnumerable());
        var suggester = mocker.CreateInstance<DiscoveryKindSuggester>();

        // Act
        var hold = await suggester.SuggestAsync(
            MappedResult("Revisiting The Manson Massacre tonight", TimeSpan.FromMinutes(50)));

        // Assert
        hold.Should().BeNull();
    }

    [Fact(DisplayName =
        "SuggestAsync does not offer a film on a mapped show when the title carries a year that differs from the film's release year, because a commentary episode named after a film with another year is not that film.")]
    public async Task mapped_show_title_year_mismatch_is_not_offered()
    {
        // Arrange
        var mocker = SetupMapped(out var films);
        var film = new Film("Manic") { Id = Guid.NewGuid() };
        film.SetRelease(CatalogueRelease.FromYear(2017));
        films.Setup(x => x.GetAll()).Returns(new[] { film }.ToAsyncEnumerable());
        var suggester = mocker.CreateInstance<DiscoveryKindSuggester>();

        // Act
        var hold = await suggester.SuggestAsync(MappedResult("Manic (2003)", TimeSpan.FromMinutes(88)));

        // Assert
        hold.Should().BeNull();
    }

    [Fact(DisplayName =
        "SuggestAsync offers a film on a mapped show when the title year equals the film's release year.")]
    public async Task mapped_show_title_year_match_is_offered()
    {
        // Arrange
        var mocker = SetupMapped(out var films);
        var film = new Film("Manic") { Id = Guid.NewGuid() };
        film.SetRelease(CatalogueRelease.FromYear(2017));
        films.Setup(x => x.GetAll()).Returns(new[] { film }.ToAsyncEnumerable());
        var suggester = mocker.CreateInstance<DiscoveryKindSuggester>();

        // Act
        var hold = await suggester.SuggestAsync(MappedResult("Manic (2017)", TimeSpan.FromMinutes(88)));

        // Assert
        hold!.Candidates.Should().ContainSingle(c => c.Key == DiscoveryKindKeys.Film(film.Id));
    }

    [Fact(DisplayName =
        "SuggestAsync does not offer a film on a mapped show when the result was released before the film's release year, because a copy cannot predate the film.")]
    public async Task mapped_show_result_older_than_the_film_is_not_offered()
    {
        // Arrange
        var mocker = SetupMapped(out var films);
        var film = new Film("Manic") { Id = Guid.NewGuid() };
        film.SetRelease(CatalogueRelease.FromYear(2017));
        films.Setup(x => x.GetAll()).Returns(new[] { film }.ToAsyncEnumerable());
        var suggester = mocker.CreateInstance<DiscoveryKindSuggester>();
        var result = MappedResult("Manic", TimeSpan.FromMinutes(88));
        result.Released = DateTime.UtcNow.AddYears(-20);

        // Act
        var hold = await suggester.SuggestAsync(result);

        // Assert
        hold.Should().BeNull();
    }

    [Fact(DisplayName =
        "SuggestAsync does not offer a film on a mapped show when the runtime is outside the catalogue duration band, because a film-length copy is the signal that separates it from commentary.")]
    public async Task mapped_show_duration_mismatch_is_not_offered()
    {
        // Arrange
        var mocker = SetupMapped(out var films);
        var film = new Film("Manic") { Id = Guid.NewGuid(), Length = TimeSpan.FromMinutes(90) };
        films.Setup(x => x.GetAll()).Returns(new[] { film }.ToAsyncEnumerable());
        var suggester = mocker.CreateInstance<DiscoveryKindSuggester>();

        // Act
        var hold = await suggester.SuggestAsync(MappedResult("Manic", TimeSpan.FromMinutes(30)));

        // Assert
        hold.Should().BeNull();
    }

    [Fact(DisplayName =
        "SuggestAsync returns nothing for a mapped show when the catalogue holds no film, because there is nothing to offer.")]
    public async Task mapped_show_without_films_offers_nothing()
    {
        // Arrange
        var mocker = SetupMapped(out _);
        var suggester = mocker.CreateInstance<DiscoveryKindSuggester>();

        // Act
        var hold = await suggester.SuggestAsync(MappedResult("Manic", TimeSpan.FromMinutes(88)));

        // Assert
        hold.Should().BeNull();
    }

    [Fact(DisplayName =
        "SuggestAsync leaves an unmapped show on the existing word-bounded rule, because #1873 only adds an exact-title path for mapped shows.")]
    public async Task unmapped_show_keeps_the_existing_rule()
    {
        // Arrange
        var mocker = SetupMapped(out var films);
        mocker.GetMock<ICatalogueParentLookup>()
            .Setup(x => x.FindByOwner(It.IsAny<EpisodeUrlOwnerIds>()))
            .ReturnsAsync((CatalogueParentMatch?)null);
        var film = new Film("The Manson Massacre") { Id = Guid.NewGuid() };
        films.Setup(x => x.GetAll()).Returns(new[] { film }.ToAsyncEnumerable());
        var suggester = mocker.CreateInstance<DiscoveryKindSuggester>();

        // Act
        var hold = await suggester.SuggestAsync(
            MappedResult("Revisiting The Manson Massacre tonight", TimeSpan.FromMinutes(50)));

        // Assert
        hold!.Candidates.Should().ContainSingle(c => c.Key == DiscoveryKindKeys.Film(film.Id));
    }

    [Fact(DisplayName =
        "SuggestAsync reads only the film repository for a mapped show, because the exact-title film rule must not add TV show, news organisation or per-organisation report reads to the common mapped path.")]
    public async Task mapped_show_reads_only_films()
    {
        // Arrange
        var mocker = SetupMapped(out var films);
        var suggester = mocker.CreateInstance<DiscoveryKindSuggester>();

        // Act
        await suggester.SuggestAsync(MappedResult("Manic", TimeSpan.FromMinutes(88)));

        // Assert
        films.Verify(x => x.GetAll(), Times.Once);
        mocker.GetMock<ITvShowRepository>().Verify(x => x.GetAll(), Times.Never);
        mocker.GetMock<INewsOrganisationRepository>().Verify(x => x.GetAll(), Times.Never);
        mocker.GetMock<INewsReportRepository>()
            .Verify(x => x.GetByNewsOrganisationId(It.IsAny<Guid>()), Times.Never);
    }

    [Fact(DisplayName =
        "SuggestAsync still reads films, TV shows and news organisations for an unmapped show, because the lazy per-collection load must not change the existing rule.")]
    public async Task unmapped_show_reads_every_collection()
    {
        // Arrange
        var mocker = SetupMapped(out var films);
        mocker.GetMock<ICatalogueParentLookup>()
            .Setup(x => x.FindByOwner(It.IsAny<EpisodeUrlOwnerIds>()))
            .ReturnsAsync((CatalogueParentMatch?)null);
        var suggester = mocker.CreateInstance<DiscoveryKindSuggester>();

        // Act
        await suggester.SuggestAsync(MappedResult("Manic", TimeSpan.FromMinutes(88)));

        // Assert
        films.Verify(x => x.GetAll(), Times.Once);
        mocker.GetMock<ITvShowRepository>().Verify(x => x.GetAll(), Times.Once);
        mocker.GetMock<INewsOrganisationRepository>().Verify(x => x.GetAll(), Times.Once);
    }

    [Fact(DisplayName =
        "SuggestAsync offers a film on a mapped show when the title equals one of its alternative titles.")]
    public async Task mapped_show_alternative_title_is_offered()
    {
        // Arrange
        var mocker = SetupMapped(out var films);
        var film = new Film("Original Name") { Id = Guid.NewGuid(), AlternativeTitles = ["Manic"] };
        films.Setup(x => x.GetAll()).Returns(new[] { film }.ToAsyncEnumerable());
        var suggester = mocker.CreateInstance<DiscoveryKindSuggester>();

        // Act
        var hold = await suggester.SuggestAsync(MappedResult("Manic", TimeSpan.FromMinutes(88)));

        // Assert
        hold!.Candidates.Should().ContainSingle(c => c.Key == DiscoveryKindKeys.Film(film.Id));
    }

    [Fact(DisplayName =
        "SuggestAsync offers a film whose own name ends in a year when the result carries the bare title, because the year is stripped on both sides and checked against the release year.")]
    public async Task mapped_show_film_name_ending_in_a_year_is_offered()
    {
        // Arrange
        var mocker = SetupMapped(out var films);
        var film = new Film("Hotel (2012)") { Id = Guid.NewGuid() };
        film.SetRelease(CatalogueRelease.FromYear(2012));
        films.Setup(x => x.GetAll()).Returns(new[] { film }.ToAsyncEnumerable());
        var suggester = mocker.CreateInstance<DiscoveryKindSuggester>();

        // Act
        var hold = await suggester.SuggestAsync(MappedResult("Hotel", TimeSpan.FromMinutes(88)));

        // Assert
        hold!.Candidates.Should().ContainSingle(c => c.Key == DiscoveryKindKeys.Film(film.Id));
    }

    [Fact(DisplayName =
        "SuggestAsync offers a film with no release when the title carries a year, because there is no release year to disagree with.")]
    public async Task mapped_show_film_without_release_and_title_year_is_offered()
    {
        // Arrange
        var mocker = SetupMapped(out var films);
        var film = new Film("Manic") { Id = Guid.NewGuid() };
        films.Setup(x => x.GetAll()).Returns(new[] { film }.ToAsyncEnumerable());
        var suggester = mocker.CreateInstance<DiscoveryKindSuggester>();

        // Act
        var hold = await suggester.SuggestAsync(MappedResult("Manic (2003)", TimeSpan.FromMinutes(88)));

        // Assert
        hold!.Candidates.Should().ContainSingle(c => c.Key == DiscoveryKindKeys.Film(film.Id) && c.Year == null);
    }

    [Fact(DisplayName =
        "SuggestAsync does not offer film Manic for the podcast-owned episode 'Our Father, The Manic Cult Leader', because a podcast-owned show takes the unmapped rule (word-bounded run of at least eight characters) and that title is not an exact match; this documents the open #1873 gap.")]
    public async Task podcast_owned_manic_title_is_a_documented_gap()
    {
        // Arrange
        var mocker = SetupMapped(out var films);
        mocker.GetMock<ICatalogueParentLookup>()
            .Setup(x => x.FindByOwner(It.IsAny<EpisodeUrlOwnerIds>()))
            .ReturnsAsync((CatalogueParentMatch?)null);
        var film = new Film("Manic") { Id = Guid.NewGuid() };
        films.Setup(x => x.GetAll()).Returns(new[] { film }.ToAsyncEnumerable());
        var suggester = mocker.CreateInstance<DiscoveryKindSuggester>();

        // Act
        var hold = await suggester.SuggestAsync(
            MappedResult("Our Father, The Manic Cult Leader", TimeSpan.FromMinutes(88)));

        // Assert
        hold.Should().BeNull();
    }

    private static AutoMocker SetupMapped(out Mock<IFilmRepository> films)
    {
        var mocker = new AutoMocker();
        mocker.GetMock<ICatalogueParentLookup>()
            .Setup(x => x.FindByOwner(It.IsAny<EpisodeUrlOwnerIds>()))
            .ReturnsAsync(CatalogueParentMatch.For(new TvShow("Mapped show") { Id = Guid.NewGuid() }));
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

    private static DiscoveryResult MappedResult(string title, TimeSpan length) =>
        new()
        {
            Id = Guid.NewGuid(),
            EpisodeName = title,
            ShowName = "Mapped show",
            Length = length,
            Released = DateTime.UtcNow.AddDays(-3),
            SpotifyId = "mappedSpotifyShow",
            Urls = new DiscoveryResultUrls { Spotify = new Uri("https://open.spotify.com/episode/7dHYrRwhSzlc0FFaMWfOGs") }
        };
}
