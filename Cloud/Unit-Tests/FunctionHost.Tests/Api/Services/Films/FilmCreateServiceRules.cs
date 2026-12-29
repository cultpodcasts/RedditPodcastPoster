using RedditPodcastPoster.EntitySearchIndexer.D1Search;
using System.Linq.Expressions;
using System.Text.Json;
using Api.Models;
using Api.Services.Catalogue;
using Api.Services.Episodes;
using Api.Services.Films;
using FluentAssertions;
using Moq;
using Moq.AutoMock;
using RedditPodcastPoster.Catalogue.Authority;
using RedditPodcastPoster.Catalogue.Authority.Imdb;
using RedditPodcastPoster.Catalogue.Identity;
using RedditPodcastPoster.CloudflareRedirect.Models;
using RedditPodcastPoster.EntitySearchIndexer.Services;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.Models.Catalogue;
using RedditPodcastPoster.Models.Cosmos;
using RedditPodcastPoster.Models.Films;
using RedditPodcastPoster.Persistence.Abstractions.FileKeys;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using RedditPodcastPoster.Search.Models;
using RedditPodcastPoster.Tmdb.Models;
using Xunit;

namespace FunctionHost.Tests.Api.Services.Films;

/// <summary>
/// RPP #1413: <c>POST film</c> creates an empty film from a TMDB / IMDb identity without moving an episode
/// (docs/create-film-from-identity.md).
/// </summary>
public class FilmCreateServiceRules
{
    private readonly DomainTestFixture _fixture = new();
    private readonly AutoMocker _mocker = new();

    // Stored as JSON, like Cosmos: every read is a copy.
    private readonly Dictionary<Guid, string> _films = [];
    private readonly List<Film> _created = [];
    private readonly List<IReadOnlyList<EpisodeSearchRecord>> _uploads = [];
    private bool _searchUploadSucceeds = true;
    private bool _createSucceeds = true;
    private TmdbMovieMetadata? _metadata;

    public FilmCreateServiceRules()
    {
        var films = _mocker.GetMock<IFilmRepository>();
        films
            .Setup(r => r.GetFilm(It.IsAny<Guid>()))
            .ReturnsAsync((Guid id) => Stored(id));
        films
            .Setup(r => r.GetAllBy(It.IsAny<Expression<Func<Film, bool>>>()))
            .Returns((Expression<Func<Film, bool>> selector) => Query(selector));
        films
            .Setup(r => r.TryCreate(It.IsAny<Film>()))
            .ReturnsAsync((Film film) =>
            {
                if (!_createSucceeds || _films.ContainsKey(film.Id))
                {
                    return false;
                }

                _created.Add(film);
                _films[film.Id] = JsonSerializer.Serialize(film);
                return true;
            });
        _mocker.GetMock<IIdentityMetadataEnricher>()
            .Setup(e => e.FetchFilmAsync(It.IsAny<int?>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => _metadata);
        _mocker.GetMock<IIdentityMetadataEnricher>()
            .Setup(e => e.ReadFilmAsync(It.IsAny<int?>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => _metadata);
        _mocker.GetMock<ICatalogueIdentityEnricher>()
            .Setup(e => e.ResolveFilmAsync(
                It.IsAny<string>(),
                It.IsAny<int?>(),
                It.IsAny<CatalogueIdentityChoice>(),
                It.IsAny<string?>(),
                It.IsAny<CancellationToken>(),
                It.IsAny<TimeSpan?>()))
            .ReturnsAsync(CatalogueIdentityAdmission.Proceed());
        _mocker.GetMock<IFileKeyAllocator>()
            .Setup(a => a.Allocate(FileKeyKind.Film, It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<string?>()))
            .ReturnsAsync((FileKeyKind _, string name, Guid _, string? _) => $"allocated-{name.ToLowerInvariant()}");
        _mocker.GetMock<IPlayableSearchDocumentSwap>()
            .Setup(s => s.UploadAsync(It.IsAny<IReadOnlyList<EpisodeSearchRecord>>(), It.IsAny<CancellationToken>()))
            .Callback<IReadOnlyList<EpisodeSearchRecord>, CancellationToken>((documents, _) => _uploads.Add(documents))
            .ReturnsAsync(() => _searchUploadSucceeds);
    }

    private Film? Stored(Guid id) =>
        _films.TryGetValue(id, out var json) ? JsonSerializer.Deserialize<Film>(json) : null;

    private async IAsyncEnumerable<Film> Query(Expression<Func<Film, bool>> selector)
    {
        var matches = _films.Keys.Select(id => Stored(id)!).Where(selector.Compile()).ToArray();
        await Task.Yield();
        foreach (var film in matches)
        {
            yield return film;
        }
    }

    private Film SeedFilm(Action<Film>? configure = null)
    {
        var film = new Film(_fixture.CreateTitle()) { Id = _fixture.CreateGuid() };
        configure?.Invoke(film);
        _films[film.Id] = JsonSerializer.Serialize(film);
        return film;
    }

    private TmdbMovieMetadata ArrangeIdentity(
        int tmdbId,
        DateOnly? releaseDate = null,
        int? releaseYear = null,
        string? publisher = null)
    {
        _metadata = new TmdbMovieMetadata(
            tmdbId,
            _fixture.CreateTitle(),
            null,
            _fixture.CreateTitle(12),
            (int)_fixture.CreateDuration().TotalMinutes,
            releaseDate,
            null,
            [],
            publisher,
            releaseYear);
        return _metadata;
    }

    private Task<FilmCreateResult> Create(FilmCreateRequest request) =>
        _mocker.CreateInstance<FilmCreateService>().CreateAsync(new FilmCreateCommand(request), CancellationToken.None);

    [Fact(DisplayName =
        "A new film is pushed to D1 at once, so it is found after the search engine moves there (#2132).")]
    public async Task new_film_is_pushed_to_d1()
    {
        // Arrange
        var tmdbId = _fixture.CreateTmdbId();
        ArrangeIdentity(tmdbId);

        // Act
        var result = await Create(new FilmCreateRequest { TmdbId = tmdbId });

        // Assert
        _mocker.GetMock<ID1SearchSyncClient>().Verify(c => c.UpsertDocuments(
            It.Is<IReadOnlyCollection<D1SearchDocument>>(documents => documents.Any(d =>
                d.Id == result.FilmId!.Value.ToString() && d.ContentKind == SearchContentKind.Film)),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact(DisplayName =
        "Creating a film by TMDB id names it from the identity title, stores the TMDB id, and keeps it empty: no services, trailers or episode, because the film starts with no playable link.")]
    public async Task create_by_tmdb_id_makes_empty_film_named_from_identity()
    {
        // Arrange
        var tmdbId = _fixture.CreateTmdbId();
        var identity = ArrangeIdentity(tmdbId, DateOnly.FromDateTime(DomainTestFixture.UtcDateDaysAgo(30)));

        // Act
        var result = await Create(new FilmCreateRequest { TmdbId = tmdbId });

        // Assert
        result.Status.Should().Be(FilmCreateStatus.Accepted);
        var film = Stored(result.FilmId!.Value)!;
        result.Name.Should().Be(identity.Title);
        film.Name.Should().Be(identity.Title);
        film.TmdbId.Should().Be(tmdbId);
        film.Description.Should().Be(identity.Overview);
        film.Length.Should().Be(TimeSpan.FromMinutes(identity.RuntimeMinutes!.Value));
        film.Services.Should().BeNullOrEmpty();
        film.Trailers.Should().BeNullOrEmpty();
        film.Removed.Should().NotBe(true);
        _created.Should().ContainSingle();
    }

    [Fact(DisplayName =
        "A film created by TMDB id is stamped once with a UTC Created taken at creation, because an Apple-URL post is allowed only for an item that has Created (#1929).")]
    public async Task created_film_is_stamped_created()
    {
        // Arrange
        var tmdbId = _fixture.CreateTmdbId();
        ArrangeIdentity(tmdbId);
        var before = DateTime.UtcNow;

        // Act
        var result = await Create(new FilmCreateRequest { TmdbId = tmdbId });

        // Assert
        var created = Stored(result.FilmId!.Value)!.Created;
        created.Should().NotBeNull();
        created!.Value.Kind.Should().Be(DateTimeKind.Utc);
        created.Value.Should().BeOnOrAfter(before).And.BeOnOrBefore(DateTime.UtcNow);
    }

    [Fact(DisplayName =
        "Creating a film by IMDb id looks the movie up by that id, stores the IMDb id and the TMDB id the lookup returns, because a curator may know only one of them.")]
    public async Task create_by_imdb_id_stores_both_ids()
    {
        // Arrange
        var imdbId = _fixture.CreateImdbId();
        var tmdbId = _fixture.CreateTmdbId();
        ArrangeIdentity(tmdbId);

        // Act
        var result = await Create(new FilmCreateRequest { ImdbId = $"  {imdbId.ToUpperInvariant()}  " });

        // Assert
        result.Status.Should().Be(FilmCreateStatus.Accepted);
        var film = Stored(result.FilmId!.Value)!;
        film.ImdbId.Should().Be(imdbId);
        film.TmdbId.Should().Be(tmdbId);
        _mocker.GetMock<IIdentityMetadataEnricher>().Verify(
            e => e.ReadFilmAsync(null, imdbId, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact(DisplayName =
        "The release comes from the identity: a full TMDB release date becomes a date release, because the film is released on that day.")]
    public async Task release_from_identity_date()
    {
        // Arrange
        var tmdbId = _fixture.CreateTmdbId();
        var date = DateOnly.FromDateTime(DomainTestFixture.UtcDateDaysAgo(90));
        ArrangeIdentity(tmdbId, date);

        // Act
        var result = await Create(new FilmCreateRequest { TmdbId = tmdbId });

        // Assert
        var release = Stored(result.FilmId!.Value)!.Release;
        release.Should().NotBeNull();
        release!.Precision.Should().Be(CatalogueReleasePrecision.Date);
        release.Date.Should().Be(date);
    }

    [Fact(DisplayName =
        "The release comes from the identity: when TMDB only knows the year, the film's release is that year, because nothing more precise is known.")]
    public async Task release_from_identity_year_only()
    {
        // Arrange
        var tmdbId = _fixture.CreateTmdbId();
        var year = DomainTestFixture.UtcDateDaysAgo(400).Year;
        ArrangeIdentity(tmdbId, releaseYear: year);

        // Act
        var result = await Create(new FilmCreateRequest { TmdbId = tmdbId });

        // Assert
        var release = Stored(result.FilmId!.Value)!.Release;
        release.Should().NotBeNull();
        release!.Precision.Should().Be(CatalogueReleasePrecision.Year);
        release.Year.Should().Be(year);
    }

    [Fact(DisplayName =
        "A title in the request names the film instead of the identity title, and a publisher in the request wins over the identity's, because the curator's words are kept.")]
    public async Task request_title_and_publisher_override_identity()
    {
        // Arrange
        var tmdbId = _fixture.CreateTmdbId();
        var identity = ArrangeIdentity(tmdbId, publisher: _fixture.CreateTitle());
        var title = _fixture.CreateTitleNotContainedIn(identity.Title);
        var publisher = _fixture.CreateTitleNotContainedIn(identity.Publisher!);

        // Act
        var result = await Create(new FilmCreateRequest
        {
            TmdbId = tmdbId,
            Title = $"  {title}  ",
            Publisher = publisher
        });

        // Assert
        var film = Stored(result.FilmId!.Value)!;
        film.Name.Should().Be(title);
        film.PublisherName.Should().Be(publisher);
    }

    [Fact(DisplayName =
        "The new film is pushed to search with the film content kind and its ids, even with no main video, because a later trailer attach and the film page both need the document.")]
    public async Task new_film_is_indexed_without_a_main_video()
    {
        // Arrange
        var tmdbId = _fixture.CreateTmdbId();
        ArrangeIdentity(tmdbId);

        // Act
        var result = await Create(new FilmCreateRequest { TmdbId = tmdbId });

        // Assert
        var document = _uploads.Should().ContainSingle().Subject.Should().ContainSingle().Subject;
        document.Id.Should().Be(result.FilmId!.Value.ToString());
        document.TmdbId.Should().Be(tmdbId);
        document.ContentKind.Should().Be(SearchContentKind.Film);
    }

    [Fact(DisplayName =
        "When a film already has the same TMDB id, the create is a conflict naming that film and writes nothing, because the identity must not be duplicated.")]
    public async Task tmdb_identity_clash_is_conflict()
    {
        // Arrange
        var tmdbId = _fixture.CreateTmdbId();
        var existing = SeedFilm(f => f.TmdbId = tmdbId);
        ArrangeIdentity(tmdbId);

        // Act
        var result = await Create(new FilmCreateRequest { TmdbId = tmdbId });

        // Assert
        result.Status.Should().Be(FilmCreateStatus.Conflict);
        result.FilmId.Should().Be(existing.Id);
        _created.Should().BeEmpty();
        _uploads.Should().BeEmpty();
        _mocker.GetMock<IIdentityMetadataEnricher>().Verify(
            e => e.FetchFilmAsync(It.IsAny<int?>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact(DisplayName =
        "When a film already has the same IMDb id, the create is a conflict naming that film and writes nothing, so re-sending the same identity is safe and returns the existing film's id.")]
    public async Task imdb_identity_clash_is_conflict()
    {
        // Arrange
        var imdbId = _fixture.CreateImdbId();
        var existing = SeedFilm(f => f.ImdbId = imdbId);
        ArrangeIdentity(_fixture.CreateTmdbId());

        // Act
        var result = await Create(new FilmCreateRequest { ImdbId = imdbId });

        // Assert
        result.Status.Should().Be(FilmCreateStatus.Conflict);
        result.FilmId.Should().Be(existing.Id);
        _created.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "When only an IMDb id is sent and the TMDB id it resolves to already belongs to a film, the create is a conflict naming that film, because the same movie is not made twice.")]
    public async Task resolved_tmdb_identity_clash_is_conflict()
    {
        // Arrange
        var tmdbId = _fixture.CreateTmdbId();
        var existing = SeedFilm(f => f.TmdbId = tmdbId);
        ArrangeIdentity(tmdbId);

        // Act
        var result = await Create(new FilmCreateRequest { ImdbId = _fixture.CreateImdbId() });

        // Assert
        result.Status.Should().Be(FilmCreateStatus.Conflict);
        result.FilmId.Should().Be(existing.Id);
        _created.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "When a film already has the name (case-insensitive), the create is a 409 conflict naming that film and writes nothing, because film names are unique.")]
    public async Task name_clash_is_conflict()
    {
        // Arrange
        var tmdbId = _fixture.CreateTmdbId();
        var identity = ArrangeIdentity(tmdbId);
        var existing = SeedFilm(f => f.Name = identity.Title.ToUpperInvariant());

        // Act
        var result = await Create(new FilmCreateRequest { TmdbId = tmdbId });

        // Assert
        result.Status.Should().Be(FilmCreateStatus.Conflict);
        result.FilmId.Should().Be(existing.Id);
        _created.Should().BeEmpty();
        _uploads.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "When another request creates the same-named film between the checks and the write, the create is a conflict naming the winner and does not push search, because creates converge on one document.")]
    public async Task lost_create_race_is_conflict_naming_winner()
    {
        // Arrange
        var tmdbId = _fixture.CreateTmdbId();
        var identity = ArrangeIdentity(tmdbId);
        var winnerId = EpisodeTrailerAttachService.NewFilmId(identity.Title);
        _films[winnerId] = JsonSerializer.Serialize(new Film(identity.Title) { Id = winnerId });
        // The name query ran before the winner's write: make this create see only the failed TryCreate.
        _mocker.GetMock<IFilmRepository>()
            .Setup(r => r.GetAllBy(It.IsAny<Expression<Func<Film, bool>>>()))
            .Returns(Query(_ => false));

        // Act
        var result = await Create(new FilmCreateRequest { TmdbId = tmdbId });

        // Assert
        result.Status.Should().Be(FilmCreateStatus.Conflict);
        result.FilmId.Should().Be(winnerId);
        _created.Should().BeEmpty();
        _uploads.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "When TMDB has no movie for the id, the create is IdentityNotFound and writes nothing, because an unverified identity must not be stored.")]
    public async Task unknown_identity_is_not_found()
    {
        // Arrange
        _metadata = null;

        // Act
        var result = await Create(new FilmCreateRequest { TmdbId = _fixture.CreateTmdbId() });

        // Assert
        result.Status.Should().Be(FilmCreateStatus.IdentityNotFound);
        _created.Should().BeEmpty();
        _uploads.Should().BeEmpty();
    }

    [Theory(DisplayName =
        "When TMDB cannot be read for an IMDb id sent alone (error status, missing key, network fault or timeout), the " +
        "create is retryable and writes nothing: a film TMDB has must not be stored from IMDb's title alone (#2118).")]
    [InlineData(typeof(InvalidOperationException))]
    [InlineData(typeof(HttpRequestException))]
    [InlineData(typeof(TaskCanceledException))]
    public async Task failed_tmdb_read_writes_nothing(Type fault)
    {
        // Arrange
        var imdbId = _fixture.CreateImdbId();
        ArrangeImdbTitle(imdbId);
        _mocker.GetMock<IIdentityMetadataEnricher>()
            .Setup(e => e.ReadFilmAsync(null, imdbId, It.IsAny<CancellationToken>()))
            .ThrowsAsync((Exception)Activator.CreateInstance(fault)!);

        // Act
        var result = await Create(new FilmCreateRequest { ImdbId = imdbId });

        // Assert
        result.Status.Should().Be(FilmCreateStatus.IdentityUnavailable);
        result.Retryable.Should().BeTrue();
        _created.Should().BeEmpty();
        _uploads.Should().BeEmpty();
        AssertNoFileKeyAllocated();
        _mocker.GetMock<IImdbSuggestionClient>().VerifyNoOtherCalls();
    }

    private ImdbSuggestion ArrangeImdbTitle(
        string imdbId,
        string? type = ImdbSuggestion.TvMovieType,
        int? year = null,
        Uri? poster = null)
    {
        var suggestion = new ImdbSuggestion(imdbId, _fixture.CreateTitle(), type, year, poster, null);
        _mocker.GetMock<IImdbSuggestionClient>()
            .Setup(c => c.SuggestAsync(imdbId, It.IsAny<CancellationToken>()))
            .ReturnsAsync([suggestion]);
        return suggestion;
    }

    [Theory(DisplayName =
        "When TMDB has no movie for an IMDb id, the film is created from IMDb's own title and year, so the curator needs only the IMDb id.")]
    [InlineData(ImdbSuggestion.MovieType)]
    [InlineData(ImdbSuggestion.TvMovieType)]
    [InlineData("tvSpecial")]
    [InlineData("short")]
    [InlineData("video")]
    public async Task imdb_only_film_is_created_from_imdb(string type)
    {
        // Arrange
        _metadata = null;
        var imdbId = _fixture.CreateImdbId();
        var year = DomainTestFixture.UtcDateDaysAgo(3650).Year;
        var suggestion = ArrangeImdbTitle(imdbId, type, year);

        // Act
        var result = await Create(new FilmCreateRequest { ImdbId = imdbId });

        // Assert
        result.Status.Should().Be(FilmCreateStatus.Accepted);
        var film = Stored(result.FilmId!.Value)!;
        film.Name.Should().Be(suggestion.Title);
        film.ImdbId.Should().Be(imdbId);
        film.TmdbId.Should().BeNull();
        film.Release!.Year.Should().Be(year);
        film.AlternativeTitles.Should().BeNull();
        _uploads.Should().ContainSingle();
    }

    [Fact(DisplayName =
        "A film created from IMDb keeps the poster IMDb gives, so it does not need one added by hand (#2131).")]
    public async Task imdb_only_film_keeps_the_imdb_poster()
    {
        // Arrange
        var imdbId = _fixture.CreateImdbId();
        var poster = new Uri($"https://images.example/{_fixture.CreateGuid():N}.jpg");
        ArrangeImdbTitle(imdbId, poster: poster);

        // Act
        var result = await Create(new FilmCreateRequest { ImdbId = imdbId });

        // Assert
        Stored(result.FilmId!.Value)!.Image.Should().Be(poster);
    }

    [Fact(DisplayName =
        "A title sent with an IMDb id that only IMDb knows names the film, because the curator's title wins.")]
    public async Task imdb_only_film_takes_the_request_title()
    {
        // Arrange
        _metadata = null;
        var imdbId = _fixture.CreateImdbId();
        ArrangeImdbTitle(imdbId);
        var title = _fixture.CreateTitle();

        // Act
        var result = await Create(new FilmCreateRequest { ImdbId = imdbId, Title = title });

        // Assert
        result.Status.Should().Be(FilmCreateStatus.Accepted);
        Stored(result.FilmId!.Value)!.Name.Should().Be(title);
    }

    [Theory(DisplayName =
        "An IMDb id that IMDb lists as something other than a film is refused and writes nothing, because a series or episode is not a film.")]
    [InlineData(ImdbSuggestion.TvSeriesType)]
    [InlineData(ImdbSuggestion.TvMiniSeriesType)]
    [InlineData("tvEpisode")]
    [InlineData("videoGame")]
    [InlineData(null)]
    public async Task imdb_non_film_is_refused(string? type)
    {
        // Arrange
        _metadata = null;
        var imdbId = _fixture.CreateImdbId();
        ArrangeImdbTitle(imdbId, type);

        // Act
        var result = await Create(new FilmCreateRequest { ImdbId = imdbId });

        // Assert
        result.Status.Should().Be(FilmCreateStatus.BadRequest);
        _created.Should().BeEmpty();
        _uploads.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "When neither TMDB nor IMDb returns the IMDb id, the create is IdentityNotFound and writes nothing, even with a title, because a mistyped id must not be stored.")]
    public async Task id_unknown_to_tmdb_and_imdb_is_not_found()
    {
        // Arrange
        _metadata = null;
        var imdbId = _fixture.CreateImdbId();
        _mocker.GetMock<IImdbSuggestionClient>()
            .Setup(c => c.SuggestAsync(imdbId, It.IsAny<CancellationToken>()))
            .ReturnsAsync([new ImdbSuggestion(
                _fixture.CreateImdbId(), _fixture.CreateTitle(), ImdbSuggestion.MovieType, null, null, null)]);

        // Act
        var result = await Create(new FilmCreateRequest { ImdbId = imdbId, Title = _fixture.CreateTitle() });

        // Assert
        result.Status.Should().Be(FilmCreateStatus.IdentityNotFound);
        _created.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "A title with no ids and an ambiguous identity returns the candidates for the curator and writes nothing, as Move to film does.")]
    public async Task ambiguous_title_returns_identity_decision()
    {
        // Arrange
        var title = _fixture.CreateTitle();
        var hold = new CatalogueIdentityHold(
            CatalogueAuthorityCandidate.FilmKind,
            title,
            [
                new CatalogueAuthorityCandidate(
                    CatalogueAuthorityCandidate.TmdbKey(_fixture.CreateTmdbId()), title, null,
                    CatalogueAuthorityCandidate.FilmKind, CatalogueAuthorityCandidate.TmdbSource, null, null),
                new CatalogueAuthorityCandidate(
                    CatalogueAuthorityCandidate.TmdbKey(_fixture.CreateTmdbId()), title, null,
                    CatalogueAuthorityCandidate.FilmKind, CatalogueAuthorityCandidate.TmdbSource, null, null)
            ]);
        _mocker.GetMock<ICatalogueIdentityEnricher>()
            .Setup(e => e.ResolveFilmAsync(
                title, null, CatalogueIdentityChoice.Unset, null, It.IsAny<CancellationToken>(), It.IsAny<TimeSpan?>()))
            .ReturnsAsync(CatalogueIdentityAdmission.NeedsPrompt(hold));

        // Act
        var result = await Create(new FilmCreateRequest { Title = title });

        // Assert
        result.Status.Should().Be(FilmCreateStatus.IdentityDecisionRequired);
        result.IdentityHold.Should().BeSameAs(hold);
        _created.Should().BeEmpty();
        _uploads.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "Re-sending a title with select and a TMDB candidate key creates the film with the chosen candidate's ids and release from the identity.")]
    public async Task select_creates_film_with_chosen_identity()
    {
        // Arrange
        var title = _fixture.CreateTitle();
        var tmdbId = _fixture.CreateTmdbId();
        var imdbId = _fixture.CreateImdbId();
        var key = CatalogueAuthorityCandidate.TmdbKey(tmdbId);
        var ids = new CatalogueAuthorityIds(imdbId, tmdbId, null);
        var date = DateOnly.FromDateTime(DomainTestFixture.UtcDateDaysAgo(60));
        ArrangeIdentity(tmdbId, date);
        _mocker.GetMock<ICatalogueIdentityEnricher>()
            .Setup(e => e.ResolveFilmAsync(
                title, null, CatalogueIdentityChoice.Select, key, It.IsAny<CancellationToken>(), It.IsAny<TimeSpan?>()))
            .ReturnsAsync(CatalogueIdentityAdmission.Proceed(ids));
        _mocker.GetMock<ICatalogueIdentityEnricher>()
            .Setup(e => e.ApplyMissing(It.IsAny<Film>(), ids))
            .Callback<Film, CatalogueAuthorityIds?>((film, _) => ids.Apply(film))
            .Returns(true);

        // Act
        var result = await Create(new FilmCreateRequest
        {
            Title = title,
            IdentityDecision = "select",
            SelectedIdentityKey = key
        });

        // Assert
        result.Status.Should().Be(FilmCreateStatus.Accepted);
        var film = Stored(result.FilmId!.Value)!;
        film.Name.Should().Be(title);
        film.TmdbId.Should().Be(tmdbId);
        film.ImdbId.Should().Be(imdbId);
        film.Release!.Date.Should().Be(date);
    }

    [Fact(DisplayName =
        "A title whose chosen identity already belongs to a film is a conflict naming that film and writes nothing, because the identity gate must not admit a duplicate.")]
    public async Task selected_identity_clash_is_conflict()
    {
        // Arrange
        var title = _fixture.CreateTitle();
        var tmdbId = _fixture.CreateTmdbId();
        var existing = SeedFilm(f => f.TmdbId = tmdbId);
        var ids = new CatalogueAuthorityIds(null, tmdbId, null);
        _mocker.GetMock<ICatalogueIdentityEnricher>()
            .Setup(e => e.ResolveFilmAsync(
                title, null, CatalogueIdentityChoice.Unset, null, It.IsAny<CancellationToken>(), It.IsAny<TimeSpan?>()))
            .ReturnsAsync(CatalogueIdentityAdmission.Proceed(ids));
        _mocker.GetMock<ICatalogueIdentityEnricher>()
            .Setup(e => e.ApplyMissing(It.IsAny<Film>(), ids))
            .Callback<Film, CatalogueAuthorityIds?>((film, _) => ids.Apply(film))
            .Returns(true);

        // Act
        var result = await Create(new FilmCreateRequest { Title = title });

        // Assert
        result.Status.Should().Be(FilmCreateStatus.Conflict);
        result.FilmId.Should().Be(existing.Id);
        _created.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "A title with identityDecision cancel is Cancelled and writes nothing.")]
    public async Task cancel_writes_nothing()
    {
        // Arrange
        var title = _fixture.CreateTitle();

        // Act
        var result = await Create(new FilmCreateRequest { Title = title, IdentityDecision = "cancel" });

        // Assert
        result.Status.Should().Be(FilmCreateStatus.Cancelled);
        _created.Should().BeEmpty();
        _uploads.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "A request with no ids and no title is a bad request, because there is nothing to create or look up.")]
    public async Task nothing_to_create_is_bad_request()
    {
        // Arrange
        var request = new FilmCreateRequest { Publisher = _fixture.CreateTitle() };

        // Act
        var result = await Create(request);

        // Assert
        result.Status.Should().Be(FilmCreateStatus.BadRequest);
        _created.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "An IMDb id that is not 'tt' followed by digits is a bad request and never reaches TMDB.")]
    public async Task malformed_imdb_id_is_bad_request()
    {
        // Arrange
        var request = new FilmCreateRequest { ImdbId = _fixture.CreateTitle() };

        // Act
        var result = await Create(request);

        // Assert
        result.Status.Should().Be(FilmCreateStatus.BadRequest);
        _mocker.GetMock<IIdentityMetadataEnricher>().Verify(
            e => e.FetchFilmAsync(It.IsAny<int?>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact(DisplayName =
        "A film name containing '/' is a bad request, because film names are used in paths; the curator sends a title.")]
    public async Task name_with_slash_is_bad_request()
    {
        // Arrange
        var tmdbId = _fixture.CreateTmdbId();
        ArrangeIdentity(tmdbId);
        var title = $"{_fixture.CreateTitle()}/{_fixture.CreateTitle()}";

        // Act
        var result = await Create(new FilmCreateRequest { TmdbId = tmdbId, Title = title });

        // Assert
        result.Status.Should().Be(FilmCreateStatus.BadRequest);
        _created.Should().BeEmpty();
        _mocker.GetMock<IIdentityMetadataEnricher>().Verify(
            e => e.FetchFilmAsync(It.IsAny<int?>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()), Times.Never);
        _mocker.GetMock<IFilmRepository>().Verify(
            r => r.GetAllBy(It.IsAny<Expression<Func<Film, bool>>>()), Times.Never);
    }

    [Theory(DisplayName =
        "A TMDB id that is not positive is a bad request and never reaches TMDB, because no movie has that id.")]
    [InlineData(0)]
    [InlineData(-1)]
    public async Task non_positive_tmdb_id_is_bad_request(int tmdbId)
    {
        // Arrange
        ArrangeIdentity(_fixture.CreateTmdbId());

        // Act
        var result = await Create(new FilmCreateRequest { TmdbId = tmdbId });

        // Assert
        result.Status.Should().Be(FilmCreateStatus.BadRequest);
        _created.Should().BeEmpty();
        _mocker.GetMock<IIdentityMetadataEnricher>().Verify(
            e => e.FetchFilmAsync(It.IsAny<int?>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact(DisplayName =
        "When both a TMDB id and an IMDb id are sent and they name the same movie, the film is stored with both ids, because the pair agrees.")]
    public async Task both_ids_naming_the_same_movie_are_stored()
    {
        // Arrange
        var tmdbId = _fixture.CreateTmdbId();
        var imdbId = _fixture.CreateImdbId();
        var identity = ArrangeIdentity(tmdbId);
        _mocker.GetMock<IIdentityMetadataEnricher>()
            .Setup(e => e.FetchFilmAsync(null, imdbId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(identity);

        // Act
        var result = await Create(new FilmCreateRequest { TmdbId = tmdbId, ImdbId = imdbId });

        // Assert
        result.Status.Should().Be(FilmCreateStatus.Accepted);
        var film = Stored(result.FilmId!.Value)!;
        film.TmdbId.Should().Be(tmdbId);
        film.ImdbId.Should().Be(imdbId);
    }

    [Fact(DisplayName =
        "When both a TMDB id and an IMDb id are sent and the IMDb id names a different movie, the create is a bad request and writes nothing, because a film must not hold two identities that disagree.")]
    public async Task both_ids_naming_different_movies_are_rejected()
    {
        // Arrange
        var tmdbId = _fixture.CreateTmdbId();
        var otherTmdbId = tmdbId + 1;
        var imdbId = _fixture.CreateImdbId();
        var identity = ArrangeIdentity(tmdbId);
        var other = identity with { Id = otherTmdbId };
        _mocker.GetMock<IIdentityMetadataEnricher>()
            .Setup(e => e.FetchFilmAsync(null, imdbId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(other);

        // Act
        var result = await Create(new FilmCreateRequest { TmdbId = tmdbId, ImdbId = imdbId });

        // Assert
        result.Status.Should().Be(FilmCreateStatus.BadRequest);
        result.Error.Should().Contain("different films");
        _created.Should().BeEmpty();
        _uploads.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "When both ids are sent and TMDB does not know the IMDb id, the create is IdentityNotFound and writes nothing, because the pair cannot be verified.")]
    public async Task both_ids_with_unknown_imdb_id_is_not_found()
    {
        // Arrange
        var tmdbId = _fixture.CreateTmdbId();
        var imdbId = _fixture.CreateImdbId();
        ArrangeIdentity(tmdbId);
        _mocker.GetMock<IIdentityMetadataEnricher>()
            .Setup(e => e.FetchFilmAsync(null, imdbId, It.IsAny<CancellationToken>()))
            .ReturnsAsync((TmdbMovieMetadata?)null);

        // Act
        var result = await Create(new FilmCreateRequest { TmdbId = tmdbId, ImdbId = imdbId });

        // Assert
        result.Status.Should().Be(FilmCreateStatus.IdentityNotFound);
        _created.Should().BeEmpty();
        _uploads.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "A title with no ids whose identity lookup finds nothing is IdentityNotFound and writes nothing, because a blank film would hold the name and could never be completed by a re-send.")]
    public async Task title_with_no_identity_found_is_not_found()
    {
        // Arrange
        var title = _fixture.CreateTitle();

        // Act
        var result = await Create(new FilmCreateRequest { Title = title });

        // Assert
        result.Status.Should().Be(FilmCreateStatus.IdentityNotFound);
        result.Error.Should().Contain("identityDecision=continue");
        _created.Should().BeEmpty();
        _uploads.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "A title with no ids whose identity lookup fails is IdentityNotFound and writes nothing, because a transient authority error must not leave a permanent blank film.")]
    public async Task title_with_failed_identity_lookup_is_not_found()
    {
        // Arrange
        var title = _fixture.CreateTitle();
        _mocker.GetMock<ICatalogueIdentityEnricher>()
            .Setup(e => e.ResolveFilmAsync(
                It.IsAny<string>(),
                It.IsAny<int?>(),
                It.IsAny<CatalogueIdentityChoice>(),
                It.IsAny<string?>(),
                It.IsAny<CancellationToken>(),
                It.IsAny<TimeSpan?>()))
            .ThrowsAsync(new InvalidOperationException(_fixture.Create<string>()));

        // Act
        var result = await Create(new FilmCreateRequest { Title = title });

        // Assert
        result.Status.Should().Be(FilmCreateStatus.IdentityNotFound);
        _created.Should().BeEmpty();
        _uploads.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "A title with identityDecision continue creates the film with no identity, because that is the curator's explicit opt-in to a film nothing could be matched to.")]
    public async Task continue_creates_film_without_identity()
    {
        // Arrange
        var title = _fixture.CreateTitle();

        // Act
        var result = await Create(new FilmCreateRequest { Title = title, IdentityDecision = "continue" });

        // Assert
        result.Status.Should().Be(FilmCreateStatus.Accepted);
        var film = Stored(result.FilmId!.Value)!;
        film.Name.Should().Be(title);
        film.TmdbId.Should().BeNull();
        film.ImdbId.Should().BeNull();
        _mocker.GetMock<IIdentityMetadataEnricher>().Verify(
            e => e.FetchFilmAsync(It.IsAny<int?>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact(DisplayName =
        "When the film holding the name-derived id was renamed after it was created, a lost create is a conflict naming the film under its current name, because telling the curator a film with this name exists would be wrong.")]
    public async Task lost_create_race_with_renamed_winner_names_the_renamed_film()
    {
        // Arrange
        var tmdbId = _fixture.CreateTmdbId();
        var identity = ArrangeIdentity(tmdbId);
        var winnerId = EpisodeTrailerAttachService.NewFilmId(identity.Title);
        var renamed = _fixture.CreateTitleNotContainedIn(identity.Title);
        _films[winnerId] = JsonSerializer.Serialize(new Film(renamed) { Id = winnerId });
        _mocker.GetMock<IFilmRepository>()
            .Setup(r => r.GetAllBy(It.IsAny<Expression<Func<Film, bool>>>()))
            .Returns(Query(_ => false));

        // Act
        var result = await Create(new FilmCreateRequest { TmdbId = tmdbId });

        // Assert
        result.Status.Should().Be(FilmCreateStatus.Conflict);
        result.FilmId.Should().Be(winnerId);
        result.Name.Should().Be(renamed);
        result.Error.Should().Contain(identity.Title).And.Contain(renamed);
        _created.Should().BeEmpty();
        _uploads.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "When the winner of a lost create has been deleted before it is read, the create is a retryable conflict with no film, because there is no film to name.")]
    public async Task lost_create_race_with_deleted_winner_asks_to_send_again()
    {
        // Arrange
        var tmdbId = _fixture.CreateTmdbId();
        ArrangeIdentity(tmdbId);
        _createSucceeds = false;

        // Act
        var result = await Create(new FilmCreateRequest { TmdbId = tmdbId });

        // Assert
        result.Status.Should().Be(FilmCreateStatus.Conflict);
        result.FilmId.Should().BeNull();
        result.Error.Should().Contain("send again");
        _created.Should().BeEmpty();
        _uploads.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "When the search push fails the film is kept and the result reports failureIndexing with the film id, because the film exists and a later film save or push indexes it.")]
    public async Task search_failure_keeps_film_and_reports_indexing_failure()
    {
        // Arrange
        var tmdbId = _fixture.CreateTmdbId();
        ArrangeIdentity(tmdbId);
        _searchUploadSucceeds = false;

        // Act
        var result = await Create(new FilmCreateRequest { TmdbId = tmdbId });

        // Assert
        result.Status.Should().Be(FilmCreateStatus.Failed);
        result.FailureIndexing.Should().BeTrue();
        Stored(result.FilmId!.Value).Should().NotBeNull();
    }

    private void GuardSays(CatalogueNameRedirectCheck check) =>
        _mocker.GetMock<ICatalogueNameRedirectGuard>()
            .Setup(g => g.Check(It.IsAny<CatalogueRedirectKind>(), It.IsAny<string>()))
            .ReturnsAsync(check);

    private void AssertNoFileKeyAllocated() =>
        _mocker.GetMock<IFileKeyAllocator>().Verify(
            a => a.Allocate(It.IsAny<FileKeyKind>(), It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<string?>()),
            Times.Never);

    [Theory(DisplayName =
        "Creating a film by identity ids whose name is a live film/ redirect source, or when the redirect store cannot be read, is a 409 Conflict (retryable only when unreadable) and writes nothing: no file key, no film, no search push (#1791).")]
    [InlineData(CatalogueNameRedirectOutcome.Blocked)]
    [InlineData(CatalogueNameRedirectOutcome.Unavailable)]
    public async Task create_by_ids_refused_by_the_redirect_guard_writes_nothing(CatalogueNameRedirectOutcome outcome)
    {
        // Arrange
        var tmdbId = _fixture.CreateTmdbId();
        var identity = ArrangeIdentity(tmdbId);
        var blocked = outcome == CatalogueNameRedirectOutcome.Blocked;
        var key = blocked ? CatalogueRedirect.KeyFor(CatalogueRedirectKind.Film, identity.Title) : null;
        var target = blocked ? _fixture.CreateTitle() : null;
        GuardSays(new CatalogueNameRedirectCheck(outcome, _fixture.Create<string>(), key, target));

        // Act
        var result = await Create(new FilmCreateRequest { TmdbId = tmdbId });

        // Assert
        result.Status.Should().Be(FilmCreateStatus.Conflict);
        result.FilmId.Should().BeNull();
        result.Retryable.Should().Be(!blocked);
        result.RedirectKey.Should().Be(key);
        result.RedirectTarget.Should().Be(target);
        _created.Should().BeEmpty();
        _uploads.Should().BeEmpty();
        AssertNoFileKeyAllocated();
        _mocker.GetMock<ICatalogueNameRedirectGuard>()
            .Verify(g => g.Check(CatalogueRedirectKind.Film, identity.Title.Trim()), Times.Once);
    }

    [Theory(DisplayName =
        "Creating a film from a title (identity lookup path) whose name is a live film/ redirect source, or when the redirect store cannot be read, is a 409 Conflict (retryable only when unreadable) and never spends the identity lookup or writes anything (#1791).")]
    [InlineData(CatalogueNameRedirectOutcome.Blocked)]
    [InlineData(CatalogueNameRedirectOutcome.Unavailable)]
    public async Task create_from_title_refused_by_the_redirect_guard_writes_nothing(CatalogueNameRedirectOutcome outcome)
    {
        // Arrange
        var title = _fixture.CreateTitle();
        var blocked = outcome == CatalogueNameRedirectOutcome.Blocked;
        var key = blocked ? CatalogueRedirect.KeyFor(CatalogueRedirectKind.Film, title) : null;
        var target = blocked ? _fixture.CreateTitle() : null;
        GuardSays(new CatalogueNameRedirectCheck(outcome, _fixture.Create<string>(), key, target));

        // Act
        var result = await Create(new FilmCreateRequest { Title = $"  {title}  ", IdentityDecision = "continue" });

        // Assert
        result.Status.Should().Be(FilmCreateStatus.Conflict);
        result.Retryable.Should().Be(!blocked);
        result.RedirectKey.Should().Be(key);
        result.RedirectTarget.Should().Be(target);
        _created.Should().BeEmpty();
        _uploads.Should().BeEmpty();
        AssertNoFileKeyAllocated();
        _mocker.GetMock<ICatalogueIdentityEnricher>().Verify(
            e => e.ResolveFilmAsync(
                It.IsAny<string>(), It.IsAny<int?>(), It.IsAny<CatalogueIdentityChoice>(), It.IsAny<string?>(),
                It.IsAny<CancellationToken>(), It.IsAny<TimeSpan?>()),
            Times.Never);
        _mocker.GetMock<ICatalogueNameRedirectGuard>()
            .Verify(g => g.Check(CatalogueRedirectKind.Film, title), Times.Once);
    }

    [Fact(DisplayName =
        "Creating a film whose name a film already holds is the existing-name 409 and never consults the redirect guard, on both the identity-ids path and the title path, even when the name is a live redirect source (#1791).")]
    public async Task existing_name_never_consults_the_redirect_guard()
    {
        // Arrange
        var tmdbId = _fixture.CreateTmdbId();
        var identity = ArrangeIdentity(tmdbId);
        var byIds = SeedFilm(f => f.Name = identity.Title);
        var byTitle = SeedFilm();
        GuardSays(new CatalogueNameRedirectCheck(
            CatalogueNameRedirectOutcome.Blocked, _fixture.Create<string>(), _fixture.Create<string>(),
            _fixture.Create<string>()));

        // Act
        var idsResult = await Create(new FilmCreateRequest { TmdbId = tmdbId });
        var titleResult = await Create(new FilmCreateRequest { Title = byTitle.Name, IdentityDecision = "continue" });

        // Assert
        idsResult.Status.Should().Be(FilmCreateStatus.Conflict);
        idsResult.FilmId.Should().Be(byIds.Id);
        idsResult.RedirectKey.Should().BeNull();
        titleResult.Status.Should().Be(FilmCreateStatus.Conflict);
        titleResult.FilmId.Should().Be(byTitle.Id);
        titleResult.RedirectKey.Should().BeNull();
        _mocker.GetMock<ICatalogueNameRedirectGuard>()
            .Verify(g => g.Check(It.IsAny<CatalogueRedirectKind>(), It.IsAny<string>()), Times.Never);
    }

    [Fact(DisplayName =
        "Creating a film with a clear name consults the redirect guard once with the film kind and the trimmed name, then creates it as before (#1791).")]
    public async Task clear_name_consults_the_guard_with_the_film_kind_and_creates()
    {
        // Arrange
        var title = _fixture.CreateTitle();

        // Act
        var result = await Create(new FilmCreateRequest { Title = $"  {title}  ", IdentityDecision = "continue" });

        // Assert
        result.Status.Should().Be(FilmCreateStatus.Accepted);
        result.Retryable.Should().BeFalse();
        _created.Should().ContainSingle();
        _mocker.GetMock<ICatalogueNameRedirectGuard>()
            .Verify(g => g.Check(CatalogueRedirectKind.Film, title), Times.Once);
    }

    [Fact(DisplayName =
        "When the redirect check is cancelled the film create stops with the cancellation before any write: no film, no file key, no search push (#1791).")]
    public async Task cancelled_redirect_check_stops_the_create_before_any_write()
    {
        // Arrange
        var tmdbId = _fixture.CreateTmdbId();
        ArrangeIdentity(tmdbId);
        _mocker.GetMock<ICatalogueNameRedirectGuard>()
            .Setup(g => g.Check(It.IsAny<CatalogueRedirectKind>(), It.IsAny<string>()))
            .ThrowsAsync(new OperationCanceledException());

        // Act
        var act = () => Create(new FilmCreateRequest { TmdbId = tmdbId });

        // Assert
        await act.Should().ThrowAsync<OperationCanceledException>();
        _created.Should().BeEmpty();
        _uploads.Should().BeEmpty();
        AssertNoFileKeyAllocated();
    }
}
