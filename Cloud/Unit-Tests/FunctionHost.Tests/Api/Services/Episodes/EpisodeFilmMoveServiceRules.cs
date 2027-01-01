using RedditPodcastPoster.Models.Podcasts;
using System.Linq.Expressions;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Moq;
using Moq.AutoMock;
using Api.Models;
using Api.Services.Catalogue;
using Api.Services.Episodes;
using RedditPodcastPoster.Catalogue.Authority;
using RedditPodcastPoster.Cloudflare.Models;
using RedditPodcastPoster.CloudflareRedirect.Models;
using RedditPodcastPoster.EntitySearchIndexer.D1Search;
using RedditPodcastPoster.EntitySearchIndexer.Extensions;
using RedditPodcastPoster.EntitySearchIndexer.Services;
using RedditPodcastPoster.Episodes.TestSupport.Fakes;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.Models.Catalogue;
using RedditPodcastPoster.Models.Cosmos;
using RedditPodcastPoster.Models.Episodes;
using RedditPodcastPoster.Models.Films;
using RedditPodcastPoster.Models.Services;
using RedditPodcastPoster.Persistence.Abstractions.FileKeys;
using RedditPodcastPoster.Persistence.FileKeys;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using RedditPodcastPoster.PodcastServices.Updaters;
using RedditPodcastPoster.Search.Models;
using RedditPodcastPoster.UrlShortening.Services;
using Xunit;

namespace FunctionHost.Tests.Api.Services.Episodes;

public class EpisodeFilmMoveServiceRules
{
    private readonly DomainTestFixture _fixture = new();
    private readonly AutoMocker _mocker = new();
    private readonly InMemoryPodcastRepository _podcasts = new();
    private readonly InMemoryEpisodeRepository _episodes = new();
    private readonly List<Film> _films = [];
    private readonly List<Film> _savedFilms = [];
    private IReadOnlyList<EpisodeSearchRecord>? _uploadedSearchDocuments;
    private bool _searchUploadSucceeds = true;
    private readonly List<Guid> _deletedShortLinks = [];
    private Func<DeleteResult> _shortLinkDelete = () => new DeleteResult(true);

    public EpisodeFilmMoveServiceRules()
    {
        _mocker.Use<IPodcastRepository>(_podcasts);
        _mocker.Use<IEpisodeRepository>(_episodes);
        var films = _mocker.GetMock<IFilmRepository>();
        films
            .Setup(r => r.GetFilm(It.IsAny<Guid>()))
            .ReturnsAsync((Guid id) => _films.SingleOrDefault(film => film.Id == id));
        films
            .Setup(r => r.GetAllBy(It.IsAny<Expression<Func<Film, bool>>>()))
            .Returns((Expression<Func<Film, bool>> selector) => _films.Where(selector.Compile()).ToAsyncEnumerable());
        TakenFileKeys<IFilmRepository, Film>(() => _films);
        _mocker.Use<IFileKeyClaimStore>(new InMemoryFileKeyClaimStore());
        var realAllocator = _mocker.CreateInstance<FileKeyAllocator>();
        _mocker.GetMock<IFileKeyAllocator>()
            .Setup(a => a.Allocate(It.IsAny<FileKeyKind>(), It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<string?>()))
            .Returns((FileKeyKind kind, string name, Guid id, string? fallbackSlug) =>
                realAllocator.Allocate(kind, name, id, fallbackSlug));
        films
            .Setup(r => r.Save(It.IsAny<Film>()))
            .Callback<Film>(film =>
            {
                _savedFilms.Add(film);
                _films.Add(film);
            })
            .Returns(Task.CompletedTask);
        _mocker.GetMock<IPlayableSearchDocumentSwap>()
            .Setup(s => s.UploadAsync(It.IsAny<IReadOnlyList<EpisodeSearchRecord>>(), It.IsAny<CancellationToken>()))
            .Callback<IReadOnlyList<EpisodeSearchRecord>, CancellationToken>(
                (documents, _) => _uploadedSearchDocuments = documents)
            .ReturnsAsync(() => _searchUploadSucceeds);
        _mocker.GetMock<IShortnerService>()
            .Setup(s => s.Delete(It.IsAny<PodcastEpisode>()))
            .Callback<PodcastEpisode>(target => _deletedShortLinks.Add(target.Episode.Id))
            .ReturnsAsync(() => _shortLinkDelete());
        // Default: no identity match (move must not depend on authority). Tests that assert fill override this.
        _mocker.GetMock<ICatalogueIdentityEnricher>()
            .Setup(e => e.ResolveFilmAsync(
                It.IsAny<string>(),
                It.IsAny<int?>(),
                It.IsAny<CatalogueIdentityChoice>(),
                It.IsAny<string?>(),
                It.IsAny<CancellationToken>(), It.IsAny<TimeSpan?>()))
            .ReturnsAsync(CatalogueIdentityAdmission.Proceed());
        _mocker.GetMock<ICatalogueIdentityEnricher>()
            .Setup(e => e.ApplyMissing(It.IsAny<Film>(), It.IsAny<CatalogueAuthorityIds?>()))
            .Returns(false);
        _mocker.GetMock<ILogger<EpisodeFilmMoveService>>();
    }

    private Task<EpisodeFilmMoveResult> Move(
        Guid podcastId,
        Guid episodeId,
        string? title = null,
        string? identityDecision = null,
        string? selectedIdentityKey = null) =>
        _mocker.CreateInstance<EpisodeFilmMoveService>().MoveAsync(
            new EpisodeFilmMoveCommand(podcastId, episodeId, new EpisodeFilmMoveRequest
            {
                Title = title,
                IdentityDecision = identityDecision,
                SelectedIdentityKey = selectedIdentityKey
            }),
            CancellationToken.None);

    [Fact(DisplayName =
        "Moving an episode to a film saves a film with the episode id, title, services and posted flags, then deletes only that episode row.")]
    public async Task move_saves_film_with_episode_id_and_deletes_episode_row()
    {
        // Arrange
        var podcast = _fixture.CreatePodcast();
        var episode = _fixture.CreateStoredEpisodeWithYouTubeOnly(podcast);
        episode.Posted = true;
        episode.OldTweeted = true;
        var sibling = _fixture.CreateStoredEpisodeWithYouTubeOnly(podcast);
        _podcasts.Seed(podcast);
        _episodes.Seed(episode, sibling);

        // Act
        var result = await Move(podcast.Id, episode.Id);

        // Assert
        result.Status.Should().Be(EpisodeFilmMoveStatus.Accepted);
        result.FilmId.Should().Be(episode.Id);
        result.Name.Should().Be(episode.Title.Trim());
        var film = _savedFilms.Should().ContainSingle().Subject;
        film.Id.Should().Be(episode.Id);
        film.Name.Should().Be(episode.Title.Trim());
        film.Posted.Should().BeTrue();
        film.Tweeted.Should().BeTrue();
        film.Services.Should().BeEquivalentTo(episode.Services);
        (await _episodes.GetEpisode(podcast.Id, episode.Id)).Should().BeNull();
        (await _episodes.GetEpisode(podcast.Id, sibling.Id)).Should().NotBeNull();
        (await _podcasts.GetPodcast(podcast.Id)).Should().NotBeNull();
    }

    [Fact(DisplayName =
        "Moving an episode asks the materialiser to turn its Spotify, Apple and YouTube ids into Services url and image before mapping, so the film keeps every platform in Services only.")]
    public async Task move_materialises_services_from_ids_before_mapping()
    {
        // Arrange
        var podcast = _fixture.CreatePodcast();
        var episode = _fixture.CreateStoredEpisodeWithYouTubeOnly(podcast);
        episode.Services = null;
        episode.Ids = new EpisodeIds
        {
            Spotify = _fixture.CreateSpotifyId(),
            Apple = _fixture.CreateAppleId(),
            YouTube = _fixture.CreateYouTubeId()
        };
        _podcasts.Seed(podcast);
        _episodes.Seed(episode);
        var materialised = new Dictionary<string, (Uri Url, Uri Image)>
        {
            [ServiceKeys.Spotify] = (_fixture.Create<Uri>(), _fixture.Create<Uri>()),
            [ServiceKeys.Apple] = (_fixture.Create<Uri>(), _fixture.Create<Uri>()),
            [ServiceKeys.YouTube] = (_fixture.Create<Uri>(), _fixture.Create<Uri>())
        };
        _mocker.GetMock<IEpisodeServiceMaterialiser>()
            .Setup(m => m.MaterialiseAsync(
                It.IsAny<RedditPodcastPoster.Models.Podcasts.Podcast>(),
                It.IsAny<Episode>(),
                It.IsAny<CancellationToken>()))
            .Callback<RedditPodcastPoster.Models.Podcasts.PodcastBase, Episode, CancellationToken>((_, item, _) =>
            {
                foreach (var (key, (url, image)) in materialised)
                {
                    EpisodeServicePresence.Upsert(item, key, url, image);
                }
            })
            .Returns(Task.CompletedTask);

        // Act
        var result = await Move(podcast.Id, episode.Id);

        // Assert
        result.Status.Should().Be(EpisodeFilmMoveStatus.Accepted);
        var film = _savedFilms.Should().ContainSingle().Subject;
        foreach (var (key, (url, image)) in materialised)
        {
            film.Services.Should().ContainKey(key);
            film.Services![key].Url.Should().Be(url);
            film.Services[key].Image.Should().Be(image);
        }

        _mocker.GetMock<IEpisodeServiceMaterialiser>().Verify(
            m => m.MaterialiseAsync(
                It.IsAny<RedditPodcastPoster.Models.Podcasts.Podcast>(),
                It.IsAny<Episode>(),
                It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Fact(DisplayName =
        "Moving an episode whose Services already carry an image keeps that image on the film, because images come over from the episode.")]
    public async Task move_keeps_existing_service_images()
    {
        // Arrange
        var podcast = _fixture.CreatePodcast();
        var episode = _fixture.CreateStoredEpisodeWithYouTubeOnly(podcast);
        var image = _fixture.Create<Uri>();
        EpisodeServicePresence.Upsert(episode, ServiceKeys.YouTube, null, image);
        _podcasts.Seed(podcast);
        _episodes.Seed(episode);

        // Act
        await Move(podcast.Id, episode.Id);

        // Assert
        var film = _savedFilms.Should().ContainSingle().Subject;
        film.Services![ServiceKeys.YouTube].Image.Should().Be(image);
    }
    [Fact(DisplayName =
        "Move to film fills IMDb/TMDB from a confident identity match (same as URL-submit film create), so the curator need not pick a candidate.")]
    public async Task move_applies_confident_film_identity()
    {
        // Arrange
        var podcast = _fixture.CreatePodcast();
        var episode = _fixture.CreateStoredEpisodeWithYouTubeOnly(podcast);
        var title = _fixture.CreateTitle();
        episode.Title = title;
        var imdb = "tt" + _fixture.Create<int>().ToString("D7");
        var tmdb = _fixture.Create<int>();
        var ids = new CatalogueAuthorityIds(imdb, tmdb, TvdbId: null);
        _mocker.GetMock<ICatalogueIdentityEnricher>()
            .Setup(e => e.ResolveFilmAsync(
                title, It.IsAny<int?>(), CatalogueIdentityChoice.Unset, null, It.IsAny<CancellationToken>(), It.IsAny<TimeSpan?>()))
            .ReturnsAsync(CatalogueIdentityAdmission.Proceed(ids));
        _mocker.GetMock<ICatalogueIdentityEnricher>()
            .Setup(e => e.ApplyMissing(It.IsAny<Film>(), ids))
            .Callback<Film, CatalogueAuthorityIds?>((doc, _) =>
            {
                doc.ImdbId = imdb;
                doc.TmdbId = tmdb;
            })
            .Returns(true);
        _podcasts.Seed(podcast);
        _episodes.Seed(episode);

        // Act
        var result = await Move(podcast.Id, episode.Id);

        // Assert
        result.Status.Should().Be(EpisodeFilmMoveStatus.Accepted);
        var film = _savedFilms.Should().ContainSingle().Subject;
        film.ImdbId.Should().Be(imdb);
        film.TmdbId.Should().Be(tmdb);
        _mocker.GetMock<IEpisodeServiceMaterialiser>().Verify(
            m => m.MaterialiseAsync(
                It.IsAny<RedditPodcastPoster.Models.Podcasts.Podcast>(),
                It.IsAny<Episode>(),
                It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Fact(DisplayName =
        "Move to film returns identityDecision candidates and writes nothing when the authority match is ambiguous, so the client can select / continue / cancel (same as URL-submit).")]
    public async Task move_returns_identity_candidates_when_ambiguous()
    {
        // Arrange
        var podcast = _fixture.CreatePodcast();
        var episode = _fixture.CreateStoredEpisodeWithYouTubeOnly(podcast);
        var title = _fixture.CreateTitle();
        episode.Title = title;
        var candidateKey = CatalogueAuthorityCandidate.TmdbKey(1);
        var hold = new CatalogueIdentityHold(
            CatalogueAuthorityCandidate.FilmKind,
            title,
            [
                new CatalogueAuthorityCandidate(
                    candidateKey,
                    title,
                    Year: null,
                    CatalogueAuthorityCandidate.FilmKind,
                    CatalogueAuthorityCandidate.TmdbSource,
                    1,
                    TvdbId: null)
            ]);
        _mocker.GetMock<ICatalogueIdentityEnricher>()
            .Setup(e => e.ResolveFilmAsync(
                title, It.IsAny<int?>(), CatalogueIdentityChoice.Unset, null, It.IsAny<CancellationToken>(), It.IsAny<TimeSpan?>()))
            .ReturnsAsync(CatalogueIdentityAdmission.NeedsPrompt(hold));
        _podcasts.Seed(podcast);
        _episodes.Seed(episode);

        // Act
        var result = await Move(podcast.Id, episode.Id);

        // Assert
        result.Status.Should().Be(EpisodeFilmMoveStatus.IdentityDecisionRequired);
        result.IdentityHold.Should().BeSameAs(hold);
        result.IdentityHold!.Candidates.Should().ContainSingle().Which.Key.Should().Be(candidateKey);
        _savedFilms.Should().BeEmpty();
        (await _episodes.GetEpisode(podcast.Id, episode.Id)).Should().NotBeNull();
        _mocker.GetMock<ICatalogueIdentityEnricher>().Verify(
            e => e.ApplyMissing(It.IsAny<Film>(), It.IsAny<CatalogueAuthorityIds?>()),
            Times.Never);
        _mocker.GetMock<IEpisodeServiceMaterialiser>().Verify(
            m => m.MaterialiseAsync(
                It.IsAny<RedditPodcastPoster.Models.Podcasts.Podcast>(),
                It.IsAny<Episode>(),
                It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact(DisplayName =
        "Move to film applies the selected IMDb/TMDB candidate on re-POST after an ambiguous prompt, then completes the move.")]
    public async Task move_applies_selected_film_identity_on_repost()
    {
        // Arrange
        var podcast = _fixture.CreatePodcast();
        var episode = _fixture.CreateStoredEpisodeWithYouTubeOnly(podcast);
        var title = _fixture.CreateTitle();
        episode.Title = title;
        var selectedKey = CatalogueAuthorityCandidate.TmdbKey(_fixture.Create<int>());
        var imdb = "tt" + _fixture.Create<int>().ToString("D7");
        var tmdb = _fixture.Create<int>();
        var ids = new CatalogueAuthorityIds(imdb, tmdb, TvdbId: null);
        _mocker.GetMock<ICatalogueIdentityEnricher>()
            .Setup(e => e.ResolveFilmAsync(
                title, It.IsAny<int?>(), CatalogueIdentityChoice.Select, selectedKey, It.IsAny<CancellationToken>(), It.IsAny<TimeSpan?>()))
            .ReturnsAsync(CatalogueIdentityAdmission.Proceed(ids));
        _mocker.GetMock<ICatalogueIdentityEnricher>()
            .Setup(e => e.ApplyMissing(It.IsAny<Film>(), ids))
            .Callback<Film, CatalogueAuthorityIds?>((doc, _) =>
            {
                doc.ImdbId = imdb;
                doc.TmdbId = tmdb;
            })
            .Returns(true);
        _podcasts.Seed(podcast);
        _episodes.Seed(episode);

        // Act
        var result = await Move(podcast.Id, episode.Id,
            identityDecision: "select", selectedIdentityKey: selectedKey);

        // Assert
        result.Status.Should().Be(EpisodeFilmMoveStatus.Accepted);
        var film = _savedFilms.Should().ContainSingle().Subject;
        film.ImdbId.Should().Be(imdb);
        film.TmdbId.Should().Be(tmdb);
        (await _episodes.GetEpisode(podcast.Id, episode.Id)).Should().BeNull();
        _mocker.GetMock<IEpisodeServiceMaterialiser>().Verify(
            m => m.MaterialiseAsync(
                It.IsAny<RedditPodcastPoster.Models.Podcasts.Podcast>(),
                It.IsAny<Episode>(),
                It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Fact(DisplayName =
        "Move to film with identityDecision continue creates the film with blank identity, so the curator can skip authority ids.")]
    public async Task move_continues_without_identity_when_continue()
    {
        // Arrange
        var podcast = _fixture.CreatePodcast();
        var episode = _fixture.CreateStoredEpisodeWithYouTubeOnly(podcast);
        var title = _fixture.CreateTitle();
        episode.Title = title;
        _mocker.GetMock<ICatalogueIdentityEnricher>()
            .Setup(e => e.ResolveFilmAsync(
                title, It.IsAny<int?>(), CatalogueIdentityChoice.Continue, null, It.IsAny<CancellationToken>(), It.IsAny<TimeSpan?>()))
            .ReturnsAsync(CatalogueIdentityAdmission.Proceed());
        _podcasts.Seed(podcast);
        _episodes.Seed(episode);

        // Act
        var result = await Move(podcast.Id, episode.Id, identityDecision: "continue");

        // Assert
        result.Status.Should().Be(EpisodeFilmMoveStatus.Accepted);
        var film = _savedFilms.Should().ContainSingle().Subject;
        film.ImdbId.Should().BeNull();
        film.TmdbId.Should().BeNull();
        _mocker.GetMock<IEpisodeServiceMaterialiser>().Verify(
            m => m.MaterialiseAsync(
                It.IsAny<RedditPodcastPoster.Models.Podcasts.Podcast>(),
                It.IsAny<Episode>(),
                It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Fact(DisplayName =
        "Move to film with identityDecision cancel writes nothing, so abandoning the identity prompt abandons the move.")]
    public async Task move_cancels_without_creating_film()
    {
        // Arrange
        var podcast = _fixture.CreatePodcast();
        var episode = _fixture.CreateStoredEpisodeWithYouTubeOnly(podcast);
        _podcasts.Seed(podcast);
        _episodes.Seed(episode);

        // Act
        var result = await Move(podcast.Id, episode.Id, identityDecision: "cancel");

        // Assert
        result.Status.Should().Be(EpisodeFilmMoveStatus.Cancelled);
        _savedFilms.Should().BeEmpty();
        (await _episodes.GetEpisode(podcast.Id, episode.Id)).Should().NotBeNull();
        _mocker.GetMock<ICatalogueIdentityEnricher>().Verify(
            e => e.ResolveFilmAsync(
                It.IsAny<string>(), It.IsAny<int?>(), It.IsAny<CatalogueIdentityChoice>(),
                It.IsAny<string?>(), It.IsAny<CancellationToken>(), It.IsAny<TimeSpan?>()),
            Times.Never);
        _mocker.GetMock<IEpisodeServiceMaterialiser>().Verify(
            m => m.MaterialiseAsync(
                It.IsAny<RedditPodcastPoster.Models.Podcasts.Podcast>(),
                It.IsAny<Episode>(),
                It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact(DisplayName =
        "Move to film leaves identity blank when identity lookup throws, so Move still completes and the curator can edit the film later.")]
    public async Task move_leaves_film_identity_blank_when_lookup_fails()
    {
        // Arrange
        var podcast = _fixture.CreatePodcast();
        var episode = _fixture.CreateStoredEpisodeWithYouTubeOnly(podcast);
        var title = _fixture.CreateTitle();
        episode.Title = title;
        _mocker.GetMock<ICatalogueIdentityEnricher>()
            .Setup(e => e.ResolveFilmAsync(
                title, It.IsAny<int?>(), CatalogueIdentityChoice.Unset, null, It.IsAny<CancellationToken>(), It.IsAny<TimeSpan?>()))
            .ThrowsAsync(new InvalidOperationException(_fixture.Create<string>()));
        _podcasts.Seed(podcast);
        _episodes.Seed(episode);

        // Act
        var result = await Move(podcast.Id, episode.Id);

        // Assert
        result.Status.Should().Be(EpisodeFilmMoveStatus.Accepted);
        var film = _savedFilms.Should().ContainSingle().Subject;
        film.ImdbId.Should().BeNull();
        film.TmdbId.Should().BeNull();
        _mocker.GetMock<ICatalogueIdentityEnricher>().Verify(
            e => e.ApplyMissing(It.IsAny<Film>(), It.IsAny<CatalogueAuthorityIds?>()),
            Times.Never);
    }

    [Fact(DisplayName =
        "Moving the last episode leaves the source podcast in place, because only the episode moves and the podcast keeps its feed settings.")]
    public async Task move_of_last_episode_keeps_podcast()
    {
        // Arrange
        var podcast = _fixture.CreatePodcast();
        var episode = _fixture.CreateStoredEpisodeWithYouTubeOnly(podcast);
        _podcasts.Seed(podcast);
        _episodes.Seed(episode);

        // Act
        var result = await Move(podcast.Id, episode.Id);

        // Assert
        result.Status.Should().Be(EpisodeFilmMoveStatus.Accepted);
        (await _podcasts.GetPodcast(podcast.Id)).Should().NotBeNull();
        (await _episodes.Count(podcast.Id)).Should().Be(0);
    }

    [Fact(DisplayName =
        "An active episode moved out of a removed podcast becomes an active film, because the episode, not the podcast, is what moves.")]
    public async Task film_from_removed_podcast_is_active()
    {
        // Arrange
        var podcast = _fixture.CreatePodcast(p => p.Removed = true);
        var episode = _fixture.CreateStoredEpisodeWithYouTubeOnly(podcast);
        _podcasts.Seed(podcast);
        _episodes.Seed(episode);

        // Act
        var result = await Move(podcast.Id, episode.Id);

        // Assert
        result.Status.Should().Be(EpisodeFilmMoveStatus.Accepted);
        _savedFilms.Should().ContainSingle().Which.IsRemoved().Should().BeFalse();
    }

    [Fact(DisplayName =
        "A title in the request names the film and its search document instead of the episode title.")]
    public async Task title_override_names_film_and_search_document()
    {
        // Arrange
        var podcast = _fixture.CreatePodcast();
        var episode = _fixture.CreateStoredEpisodeWithYouTubeOnly(podcast);
        _podcasts.Seed(podcast);
        _episodes.Seed(episode);
        var title = _fixture.CreateTitle();

        // Act
        var result = await Move(podcast.Id, episode.Id, "  " + title + "  ");

        // Assert
        result.Status.Should().Be(EpisodeFilmMoveStatus.Accepted);
        result.Name.Should().Be(title);
        _savedFilms.Should().ContainSingle().Which.Name.Should().Be(title);
        _uploadedSearchDocuments.Should().ContainSingle().Which.Title.Should().Be(title);
    }

    [Fact(DisplayName =
        "The search document keeps the episode guid and switches ContentKind to Film with no series name, as kind transfer does.")]
    public async Task search_swap_uses_same_guid_and_film_kind()
    {
        // Arrange
        var podcast = _fixture.CreatePodcast();
        var episode = _fixture.CreateStoredEpisodeWithYouTubeOnly(podcast);
        _podcasts.Seed(podcast);
        _episodes.Seed(episode);

        // Act
        await Move(podcast.Id, episode.Id);

        // Assert
        var document = _uploadedSearchDocuments.Should().ContainSingle().Subject;
        document.Id.Should().Be(episode.Id.ToString());
        document.ContentKind.Should().Be(SearchContentKind.Film);
        document.SeriesName.Should().BeNull();
    }

    [Fact(DisplayName =
        "When another film already has the name, the move is a conflict and nothing is written, because film names are unique case-insensitively.")]
    public async Task name_clash_is_conflict()
    {
        // Arrange
        var podcast = _fixture.CreatePodcast();
        var episode = _fixture.CreateStoredEpisodeWithYouTubeOnly(podcast);
        _podcasts.Seed(podcast);
        _episodes.Seed(episode);
        var existing = CatalogueParentKindMapper.ToFilm(podcast, _fixture.CreateStoredEpisodeWithYouTubeOnly(podcast));
        existing.Name = episode.Title.Trim().ToUpperInvariant();
        _films.Add(existing);

        // Act
        var result = await Move(podcast.Id, episode.Id);

        // Assert
        result.Status.Should().Be(EpisodeFilmMoveStatus.Conflict);
        result.FilmId.Should().Be(existing.Id);
        _savedFilms.Should().BeEmpty();
        _uploadedSearchDocuments.Should().BeNull();
        (await _episodes.GetEpisode(podcast.Id, episode.Id)).Should().NotBeNull();
    }


    private void GuardSays(CatalogueNameRedirectCheck check) =>
        _mocker.GetMock<ICatalogueNameRedirectGuard>()
            .Setup(g => g.Check(It.IsAny<CatalogueRedirectKind>(), It.IsAny<string>()))
            .ReturnsAsync(check);

    [Theory(DisplayName =
        "Moving an episode to a new film whose name is a live film/ redirect source, or when the redirect store cannot be read, is a Conflict (retryable only when unreadable): no file key, film, search push or episode delete, and the episode row stays (#1791).")]
    [InlineData(CatalogueNameRedirectOutcome.Blocked)]
    [InlineData(CatalogueNameRedirectOutcome.Unavailable)]
    public async Task new_film_refused_by_the_redirect_guard_writes_nothing(CatalogueNameRedirectOutcome outcome)
    {
        // Arrange
        var podcast = _fixture.CreatePodcast();
        var episode = _fixture.CreateStoredEpisodeWithYouTubeOnly(podcast);
        _podcasts.Seed(podcast);
        _episodes.Seed(episode);
        var blocked = outcome == CatalogueNameRedirectOutcome.Blocked;
        var key = blocked ? CatalogueRedirect.KeyFor(CatalogueRedirectKind.Film, episode.Title.Trim()) : null;
        var target = blocked ? _fixture.CreateTitle() : null;
        GuardSays(new CatalogueNameRedirectCheck(outcome, _fixture.Create<string>(), key, target));

        // Act
        var result = await Move(podcast.Id, episode.Id);

        // Assert
        result.Status.Should().Be(EpisodeFilmMoveStatus.Conflict);
        result.Retryable.Should().Be(!blocked);
        result.RedirectKey.Should().Be(key);
        result.RedirectTarget.Should().Be(target);
        _savedFilms.Should().BeEmpty();
        _uploadedSearchDocuments.Should().BeNull();
        (await _episodes.GetEpisode(podcast.Id, episode.Id)).Should().NotBeNull();
        _mocker.GetMock<IFileKeyAllocator>().Verify(
            a => a.Allocate(It.IsAny<FileKeyKind>(), It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<string?>()),
            Times.Never);
        _mocker.GetMock<ICatalogueNameRedirectGuard>()
            .Verify(g => g.Check(CatalogueRedirectKind.Film, episode.Title.Trim()), Times.Once);
    }

    [Fact(DisplayName =
        "A name a film already holds is the existing-name Conflict and, like a resume of a film with the episode id, never consults the redirect guard, even when the name is a live redirect source (#1791).")]
    public async Task existing_name_and_resume_never_consult_the_redirect_guard()
    {
        // Arrange
        var podcast = _fixture.CreatePodcast();
        var clashing = _fixture.CreateStoredEpisodeWithYouTubeOnly(podcast);
        var resuming = _fixture.CreateStoredEpisodeWithYouTubeOnly(podcast);
        _podcasts.Seed(podcast);
        _episodes.Seed(clashing, resuming);
        var existing = CatalogueParentKindMapper.ToFilm(podcast, _fixture.CreateStoredEpisodeWithYouTubeOnly(podcast));
        existing.Name = clashing.Title.Trim();
        _films.Add(existing);
        _films.Add(CatalogueParentKindMapper.ToFilm(podcast, resuming));
        GuardSays(new CatalogueNameRedirectCheck(
            CatalogueNameRedirectOutcome.Blocked, _fixture.Create<string>(), _fixture.Create<string>(),
            _fixture.Create<string>()));

        // Act
        var clash = await Move(podcast.Id, clashing.Id);
        var resume = await Move(podcast.Id, resuming.Id);

        // Assert
        clash.Status.Should().Be(EpisodeFilmMoveStatus.Conflict);
        clash.FilmId.Should().Be(existing.Id);
        clash.RedirectKey.Should().BeNull();
        resume.Status.Should().Be(EpisodeFilmMoveStatus.Accepted);
        _mocker.GetMock<ICatalogueNameRedirectGuard>()
            .Verify(g => g.Check(It.IsAny<CatalogueRedirectKind>(), It.IsAny<string>()), Times.Never);
    }

    [Fact(DisplayName =
        "Moving an episode to a new film with a clear name consults the redirect guard once with the film kind and the request title (trimmed), then moves as before (#1791).")]
    public async Task clear_name_consults_the_guard_with_the_film_kind_and_moves()
    {
        // Arrange
        var podcast = _fixture.CreatePodcast();
        var episode = _fixture.CreateStoredEpisodeWithYouTubeOnly(podcast);
        _podcasts.Seed(podcast);
        _episodes.Seed(episode);
        var title = _fixture.CreateTitle();

        // Act
        var result = await Move(podcast.Id, episode.Id, $"  {title}  ");

        // Assert
        result.Status.Should().Be(EpisodeFilmMoveStatus.Accepted);
        result.Retryable.Should().BeFalse();
        _savedFilms.Should().ContainSingle().Which.Name.Should().Be(title);
        _mocker.GetMock<ICatalogueNameRedirectGuard>()
            .Verify(g => g.Check(CatalogueRedirectKind.Film, title), Times.Once);
    }

    [Fact(DisplayName =
        "When the redirect check is cancelled the episode move to a film fails before any write and the episode row stays (#1791).")]
    public async Task cancelled_redirect_check_fails_the_move_before_any_write()
    {
        // Arrange
        var podcast = _fixture.CreatePodcast();
        var episode = _fixture.CreateStoredEpisodeWithYouTubeOnly(podcast);
        _podcasts.Seed(podcast);
        _episodes.Seed(episode);
        _mocker.GetMock<ICatalogueNameRedirectGuard>()
            .Setup(g => g.Check(It.IsAny<CatalogueRedirectKind>(), It.IsAny<string>()))
            .ThrowsAsync(new OperationCanceledException());

        // Act
        var result = await Move(podcast.Id, episode.Id);

        // Assert
        result.Status.Should().Be(EpisodeFilmMoveStatus.Failed);
        _savedFilms.Should().BeEmpty();
        _uploadedSearchDocuments.Should().BeNull();
        (await _episodes.GetEpisode(podcast.Id, episode.Id)).Should().NotBeNull();
    }

    [Fact(DisplayName =
        "A title containing '/' is a bad request and nothing is written, because the film route uses the name as one path segment.")]
    public async Task slash_in_title_is_bad_request()
    {
        // Arrange
        var podcast = _fixture.CreatePodcast();
        var episode = _fixture.CreateStoredEpisodeWithYouTubeOnly(podcast);
        _podcasts.Seed(podcast);
        _episodes.Seed(episode);

        // Act
        var result = await Move(podcast.Id, episode.Id, _fixture.CreateTitle() + "/" + _fixture.CreateTitle());

        // Assert
        result.Status.Should().Be(EpisodeFilmMoveStatus.BadRequest);
        _savedFilms.Should().BeEmpty();
        (await _episodes.GetEpisode(podcast.Id, episode.Id)).Should().NotBeNull();
    }

    [Fact(DisplayName =
        "A removed episode cannot be moved to a film, because only active episodes are moved, and the search swap receives no upload.")]
    public async Task removed_episode_is_bad_request()
    {
        // Arrange
        var podcast = _fixture.CreatePodcast();
        var episode = _fixture.CreateStoredEpisodeWithYouTubeOnly(podcast);
        episode.Removed = true;
        _podcasts.Seed(podcast);
        _episodes.Seed(episode);

        // Act
        var result = await Move(podcast.Id, episode.Id);

        // Assert
        result.Status.Should().Be(EpisodeFilmMoveStatus.BadRequest);
        _savedFilms.Should().BeEmpty();
        _uploadedSearchDocuments.Should().BeNull();
    }

    [Theory(DisplayName =
        "A held or rejected episode cannot be moved to a new film, because a split-off stays hidden until a curator approves it, and nothing is written.")]
    [InlineData(ApprovalStatus.AwaitingApproval)]
    [InlineData(ApprovalStatus.Rejected)]
    public async Task held_episode_is_bad_request(ApprovalStatus status)
    {
        // Arrange
        var podcast = _fixture.CreatePodcast();
        var episode = _fixture.CreateStoredEpisodeWithYouTubeOnly(podcast);
        episode.ApprovalStatus = status;
        _podcasts.Seed(podcast);
        _episodes.Seed(episode);

        // Act
        var result = await Move(podcast.Id, episode.Id);

        // Assert
        result.Status.Should().Be(EpisodeFilmMoveStatus.BadRequest);
        result.Error.Should().Be("An episode held for approval cannot be moved to a film");
        _savedFilms.Should().BeEmpty();
        _uploadedSearchDocuments.Should().BeNull();
        (await _episodes.GetEpisode(podcast.Id, episode.Id)).Should().NotBeNull();
    }

    [Fact(DisplayName =
        "An unknown podcast or an episode not in that podcast is not found.")]
    public async Task unknown_episode_is_not_found()
    {
        // Arrange
        var podcast = _fixture.CreatePodcast();
        _podcasts.Seed(podcast);

        // Act
        var missingEpisode = await Move(podcast.Id, _fixture.CreateGuid());
        var missingPodcast = await Move(_fixture.CreateGuid(), _fixture.CreateGuid());

        // Assert
        missingEpisode.Status.Should().Be(EpisodeFilmMoveStatus.NotFound);
        missingPodcast.Status.Should().Be(EpisodeFilmMoveStatus.NotFound);
    }

    [Fact(DisplayName =
        "When the search swap fails, the episode row is kept and the result is Failed, so the source is never lost before search points at the film.")]
    public async Task search_failure_keeps_episode_row()
    {
        // Arrange
        var podcast = _fixture.CreatePodcast();
        var episode = _fixture.CreateStoredEpisodeWithYouTubeOnly(podcast);
        _podcasts.Seed(podcast);
        _episodes.Seed(episode);
        _searchUploadSucceeds = false;

        // Act
        var result = await Move(podcast.Id, episode.Id);

        // Assert
        result.Status.Should().Be(EpisodeFilmMoveStatus.Failed);
        result.FailureIndexing.Should().BeTrue();
        (await _episodes.GetEpisode(podcast.Id, episode.Id)).Should().NotBeNull();
    }

    [Fact(DisplayName =
        "Re-sending after a failed search swap resumes: the film with the episode id is reused, search is swapped and the episode row is deleted.")]
    public async Task resend_after_search_failure_resumes()
    {
        // Arrange
        var podcast = _fixture.CreatePodcast();
        var episode = _fixture.CreateStoredEpisodeWithYouTubeOnly(podcast);
        _podcasts.Seed(podcast);
        _episodes.Seed(episode);
        var title = _fixture.CreateTitle();
        _searchUploadSucceeds = false;
        await Move(podcast.Id, episode.Id, title);
        _searchUploadSucceeds = true;

        // Act
        var result = await Move(podcast.Id, episode.Id);

        // Assert
        result.Status.Should().Be(EpisodeFilmMoveStatus.Accepted);
        result.Name.Should().Be(title);
        _savedFilms.Should().ContainSingle();
        _uploadedSearchDocuments.Should().ContainSingle().Which.Title.Should().Be(title);
        (await _episodes.GetEpisode(podcast.Id, episode.Id)).Should().BeNull();
    }

    [Fact(DisplayName =
        "The search document is the same one the film edit and the film pull indexer write, so the next pull run does not rewrite it.")]
    public async Task search_document_matches_film_edit_shape()
    {
        // Arrange
        var podcast = _fixture.CreatePodcast();
        var episode = _fixture.CreateStoredEpisodeWithYouTubeOnly(podcast);
        _podcasts.Seed(podcast);
        _episodes.Seed(episode);

        // Act
        await Move(podcast.Id, episode.Id);

        // Assert
        var film = _savedFilms.Should().ContainSingle().Subject;
        _uploadedSearchDocuments.Should().ContainSingle()
            .Which.Should().BeEquivalentTo(CataloguePlayableSearchDocument.For(film));
    }

    [Fact(DisplayName =
        "After a move the episode's short-link record is deleted, so the Shortner finds the film in search and redirects the old short link straight to the film page.")]
    public async Task move_deletes_short_link()
    {
        // Arrange
        var podcast = _fixture.CreatePodcast();
        var episode = _fixture.CreateStoredEpisodeWithYouTubeOnly(podcast);
        _podcasts.Seed(podcast);
        _episodes.Seed(episode);

        // Act
        await Move(podcast.Id, episode.Id);

        // Assert
        _deletedShortLinks.Should().ContainSingle().Which.Should().Be(episode.Id);
    }

    [Fact(DisplayName =
        "When the search swap fails the short-link record is kept, because the old link must still reach the episode that has not moved yet.")]
    public async Task search_failure_keeps_short_link()
    {
        // Arrange
        var podcast = _fixture.CreatePodcast();
        var episode = _fixture.CreateStoredEpisodeWithYouTubeOnly(podcast);
        _podcasts.Seed(podcast);
        _episodes.Seed(episode);
        _searchUploadSucceeds = false;

        // Act
        await Move(podcast.Id, episode.Id);

        // Assert
        _deletedShortLinks.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "A short-link delete failure does not fail the move, because the film, search and episode row are already done.")]
    public async Task short_link_failure_still_accepts()
    {
        // Arrange
        var podcast = _fixture.CreatePodcast();
        var episode = _fixture.CreateStoredEpisodeWithYouTubeOnly(podcast);
        _podcasts.Seed(podcast);
        _episodes.Seed(episode);
        _shortLinkDelete = () => throw new InvalidOperationException("synthetic KV failure");

        // Act
        var result = await Move(podcast.Id, episode.Id);

        // Assert
        result.Status.Should().Be(EpisodeFilmMoveStatus.Accepted);
        (await _episodes.GetEpisode(podcast.Id, episode.Id)).Should().BeNull();
    }

    [Fact(DisplayName =
        "Re-sending after a completed move is accepted for the same film without writing again, so a double click or a lost response is not an error.")]
    public async Task resend_after_completed_move_is_accepted()
    {
        // Arrange
        var podcast = _fixture.CreatePodcast();
        var episode = _fixture.CreateStoredEpisodeWithYouTubeOnly(podcast);
        _podcasts.Seed(podcast);
        _episodes.Seed(episode);
        var title = _fixture.CreateTitle();
        await Move(podcast.Id, episode.Id, title);
        _uploadedSearchDocuments = null;

        // Act
        var result = await Move(podcast.Id, episode.Id);

        // Assert
        result.Status.Should().Be(EpisodeFilmMoveStatus.Accepted);
        result.FilmId.Should().Be(episode.Id);
        result.Name.Should().Be(title);
        _savedFilms.Should().ContainSingle();
        _uploadedSearchDocuments.Should().BeNull();
    }

    [Fact(DisplayName =
        "Moving an episode with an emoji-only title to a film stores a key built from the film id (film-id_…), never an empty or underscore key.")]
    public async Task move_with_non_latin_title_gets_id_key()
    {
        // Arrange
        var podcast = _fixture.CreatePodcast();
        var episode = _fixture.CreateStoredEpisodeWithYouTubeOnly(podcast);
        episode.Title = "🎙️📻 ✨";
        _podcasts.Seed(podcast);
        _episodes.Seed(episode);

        // Act
        var result = await Move(podcast.Id, episode.Id);

        // Assert
        result.Status.Should().Be(EpisodeFilmMoveStatus.Accepted);
        var film = _savedFilms.Should().ContainSingle().Subject;
        film.FileKey.Should().Be(FileKeyFactory.FilmPrefix + FileKeyFactory.GetIdSlug(episode.Id));
    }

    [Fact(DisplayName =
        "Moving an episode whose title slug is already another film's key gives the new film a numbered key instead of a duplicate.")]
    public async Task move_with_taken_key_gets_suffix()
    {
        // Arrange
        var podcast = _fixture.CreatePodcast();
        var episode = _fixture.CreateStoredEpisodeWithYouTubeOnly(podcast);
        _podcasts.Seed(podcast);
        _episodes.Seed(episode);
        var holder = new Film(_fixture.CreateTitle()) { Id = _fixture.CreateGuid() };
        holder.FileKey = FileKeyFactory.GetFilmFileKey(episode.Title.Trim());
        _films.Add(holder);

        // Act
        var result = await Move(podcast.Id, episode.Id);

        // Assert
        result.Status.Should().Be(EpisodeFilmMoveStatus.Accepted);
        _savedFilms.Should().ContainSingle().Which.FileKey.Should().Be(holder.FileKey + "_2");
    }

    private void TakenFileKeys<TRepository, TEntity>(Func<IEnumerable<TEntity>> store)
        where TRepository : class, IFilterableRepository<TEntity>
        where TEntity : class =>
        _mocker.GetMock<TRepository>()
            .Setup(r => r.GetAllBy(
                It.IsAny<Expression<Func<TEntity, bool>>>(),
                It.IsAny<Expression<Func<TEntity, string>>>()))
            .Returns((Expression<Func<TEntity, bool>> selector, Expression<Func<TEntity, string>> projection) =>
                store().Where(selector.Compile()).Select(projection.Compile()).ToAsyncEnumerable());

    private (List<string> Upserted, List<string> Deleted) CaptureD1()
    {
        var upserted = new List<string>();
        var deleted = new List<string>();
        _mocker.GetMock<ID1SearchSyncClient>()
            .Setup(c => c.UpsertDocuments(It.IsAny<IReadOnlyCollection<D1SearchDocument>>(), It.IsAny<CancellationToken>()))
            .Callback<IReadOnlyCollection<D1SearchDocument>, CancellationToken>((docs, _) => upserted.AddRange(docs.Select(d => d.Id)))
            .ReturnsAsync(D1SearchSyncResult.Empty);
        _mocker.GetMock<ID1SearchSyncClient>()
            .Setup(c => c.DeleteDocuments(It.IsAny<IReadOnlyCollection<string>>(), It.IsAny<CancellationToken>()))
            .Callback<IReadOnlyCollection<string>, CancellationToken>((ids, _) => deleted.AddRange(ids))
            .ReturnsAsync(D1SearchSyncResult.Empty);
        return (upserted, deleted);
    }

    [Fact(DisplayName =
        "Moving an episode to a film upserts the film's D1 document, which has the episode's id and so replaces the episode's D1 row (#1875, #1885).")]
    public async Task move_mirrors_film_upsert_to_d1()
    {
        // Arrange
        var podcast = _fixture.CreatePodcast();
        var episode = _fixture.CreateStoredEpisodeWithYouTubeOnly(podcast);
        _podcasts.Seed(podcast);
        _episodes.Seed(episode);
        var (upserted, deleted) = CaptureD1();

        // Act
        var result = await Move(podcast.Id, episode.Id);

        // Assert
        result.Status.Should().Be(EpisodeFilmMoveStatus.Accepted);
        upserted.Should().Equal(episode.Id.ToString());
        deleted.Should().Equal();
    }

    [Fact(DisplayName =
        "Moving an episode to a film hands its audit log to the film (#2194).")]
    public async Task move_to_film_carries_audit_log()
    {
        // Arrange
        var podcast = _fixture.CreatePodcast();
        var episode = _fixture.CreateStoredEpisodeWithYouTubeOnly(podcast);
        List<AuditRecord> earlier = [new AuditRecord { At = DateTime.UtcNow.AddDays(-1), Op = "update" }];
        episode.AuditLog = earlier;
        _podcasts.Seed(podcast);
        _episodes.Seed(episode);

        // Act
        await Move(podcast.Id, episode.Id);

        // Assert
        var film = _savedFilms.Should().ContainSingle().Subject;
        film.MovedFrom.Should().NotBeNull();
        film.MovedFrom!.Log.Should().BeEquivalentTo(earlier);
        film.MovedFrom.FromParentId.Should().Be(podcast.Id);
    }
}
