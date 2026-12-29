using RedditPodcastPoster.EntitySearchIndexer.D1Search;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Moq;
using Moq.AutoMock;
using Api.Models;
using Api.Services.Catalogue;
using Api.Services.News;
using Api.Services.YouTube;
using RedditPodcastPoster.Cloudflare.Models;
using RedditPodcastPoster.CloudflareRedirect.Models;
using RedditPodcastPoster.CloudflareRedirect.Services;
using RedditPodcastPoster.EntitySearchIndexer.Extensions;
using RedditPodcastPoster.EntitySearchIndexer.Services;
using RedditPodcastPoster.Episodes.TestSupport.Fakes;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.Models.Catalogue;
using RedditPodcastPoster.Models.Episodes;
using RedditPodcastPoster.Models.Films;
using RedditPodcastPoster.Models.News;
using RedditPodcastPoster.Models.Services;
using RedditPodcastPoster.Models.TvShows;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using RedditPodcastPoster.Search.Models;
using RedditPodcastPoster.UrlShortening.Services;
using Xunit;

namespace FunctionHost.Tests.Api.Services.News;

/// <summary>#1644: Migrate a TV show and its TV episodes into a news show and news reports, preserving GUIDs.</summary>
public class TvShowNewsShowMoveServiceRules
{
    private readonly DomainTestFixture _fixture = new();
    private readonly AutoMocker _mocker = new();
    private readonly List<NewsReport> _reports = [];
    private readonly List<NewsOrganisation> _organisations = [];
    private readonly List<NewsShow> _newsShows = [];
    private readonly List<TvShow> _shows = [];
    private readonly List<TvShowEpisode> _tvEpisodes = [];
    private readonly List<(Guid ShowId, Guid EpisodeId)> _tvEpisodeDeletes = [];
    private readonly List<Guid> _deletedShows = [];
    private readonly List<Film> _films = [];
    private readonly List<IReadOnlyList<EpisodeSearchRecord>> _uploads = [];
    private readonly List<IReadOnlyList<Guid>> _deletedSearchBatches = [];
    private bool _searchUploadSucceeds = true;
    private bool _searchDeleteSucceeds = true;
    private readonly List<Guid> _shortLinkDeletes = [];
    private readonly InMemoryParentIndexingLockStore _locks = new();
    private ServiceIdConflict? _serviceIdConflict;
    private ChannelWideYouTubeClaimConflict? _channelWideConflict;
    private IReadOnlySet<Guid>? _lastServiceIdsExcluded;
    private IReadOnlySet<Guid>? _lastChannelWideExcluded;
    private readonly List<CatalogueRedirect> _redirects = [];
    private bool _redirectSafe = true;
    private bool _redirectWriteThrows;
    private bool _redirectWriteRefused;
    private bool _repointThrows;
    private readonly List<(CatalogueRedirect Moved, bool RedirectWritten, int DeletedTvRows)> _repoints = [];

    public TvShowNewsShowMoveServiceRules()
    {
        var shows = _mocker.GetMock<ITvShowRepository>();
        shows
            .Setup(r => r.GetTvShow(It.IsAny<Guid>()))
            .ReturnsAsync((Guid id) => _shows.SingleOrDefault(show => show.Id == id));
        shows
            .Setup(r => r.Delete(It.IsAny<Guid>()))
            .Callback<Guid>(id =>
            {
                _deletedShows.Add(id);
                _shows.RemoveAll(show => show.Id == id);
            })
            .Returns(Task.CompletedTask);

        var tvEpisodes = _mocker.GetMock<ITvShowEpisodeRepository>();
        tvEpisodes
            .Setup(r => r.GetByTvShowId(It.IsAny<Guid>()))
            .Returns((Guid showId) => _tvEpisodes
                .Where(item => item.TvShowId == showId).ToAsyncEnumerable());
        tvEpisodes
            .Setup(r => r.Delete(It.IsAny<Guid>(), It.IsAny<Guid>()))
            .Callback<Guid, Guid>((showId, episodeId) =>
            {
                _tvEpisodeDeletes.Add((showId, episodeId));
                _tvEpisodes.RemoveAll(item => item.TvShowId == showId && item.Id == episodeId);
            })
            .Returns(Task.CompletedTask);

        _mocker.GetMock<INewsOrganisationRepository>()
            .Setup(r => r.GetNewsOrganisation(It.IsAny<Guid>()))
            .ReturnsAsync((Guid id) => _organisations.SingleOrDefault(item => item.Id == id));

        var newsShows = _mocker.GetMock<INewsShowRepository>();
        newsShows
            .Setup(r => r.GetNewsShow(It.IsAny<Guid>()))
            .ReturnsAsync((Guid id) => _newsShows.SingleOrDefault(show => show.Id == id));
        newsShows
            .Setup(r => r.GetByNewsOrganisationId(It.IsAny<Guid>()))
            .Returns((Guid organisationId) => _newsShows
                .Where(show => show.NewsOrganisationId == organisationId).ToAsyncEnumerable());
        newsShows
            .Setup(r => r.Save(It.IsAny<NewsShow>()))
            .Callback<NewsShow>(show =>
            {
                _newsShows.RemoveAll(existing => existing.Id == show.Id);
                _newsShows.Add(show);
            })
            .Returns(Task.CompletedTask);

        var reports = _mocker.GetMock<INewsReportRepository>();
        reports
            .Setup(r => r.GetNewsReport(It.IsAny<Guid>(), It.IsAny<Guid>()))
            .ReturnsAsync((Guid organisationId, Guid reportId) => _reports.SingleOrDefault(
                item => item.NewsOrganisationId == organisationId && item.Id == reportId));
        reports
            .Setup(r => r.GetByNewsOrganisationId(
                It.IsAny<Guid>(), It.IsAny<System.Linq.Expressions.Expression<Func<NewsReport, bool>>>()))
            .Returns((Guid organisationId, System.Linq.Expressions.Expression<Func<NewsReport, bool>> selector) =>
                _reports.Where(report => report.NewsOrganisationId == organisationId)
                    .Where(selector.Compile()).ToAsyncEnumerable());
        reports
            .Setup(r => r.Save(It.IsAny<IEnumerable<NewsReport>>()))
            .Callback<IEnumerable<NewsReport>>(items =>
            {
                foreach (var item in items)
                {
                    _reports.RemoveAll(existing => existing.Id == item.Id);
                    _reports.Add(item);
                }
            })
            .Returns(Task.CompletedTask);

        _mocker.GetMock<IFilmRepository>()
            .Setup(r => r.GetFilm(It.IsAny<Guid>()))
            .ReturnsAsync((Guid id) => _films.SingleOrDefault(film => film.Id == id));

        _mocker.GetMock<INewsShowService>()
            .Setup(s => s.CreateAsync(It.IsAny<NewsShowCreateCommand>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((NewsShowCreateCommand command, CancellationToken _) =>
            {
                var existing = _newsShows.FirstOrDefault(show =>
                    show.NewsOrganisationId == command.NewsOrganisationId &&
                    string.Equals(show.Name, command.Name?.Trim(), StringComparison.OrdinalIgnoreCase));
                if (existing is not null)
                {
                    return new NewsShowCreateResult(
                        NewsShowCreateStatus.Conflict,
                        Id: existing.Id,
                        Name: existing.Name,
                        NewsOrganisationId: existing.NewsOrganisationId,
                        Error: "A news show with this name already exists");
                }

                var organisation = _organisations.Single(item => item.Id == command.NewsOrganisationId);
                var show = new NewsShow(command.Name!.Trim())
                {
                    Id = _fixture.CreateGuid(),
                    NewsOrganisationId = command.NewsOrganisationId,
                    NewsOrganisationName = organisation.Name,
                    Removed = command.Removed,
                    IndexRemoved = command.IndexRemoved,
                    KnownTerms = command.KnownTerms?.ToArray(),
                    MigratedFromTvShowId = command.MigratedFromTvShowId
                };
                _newsShows.Add(show);
                return new NewsShowCreateResult(
                    NewsShowCreateStatus.Accepted,
                    Id: show.Id,
                    Name: show.Name,
                    NewsOrganisationId: show.NewsOrganisationId,
                    NewsOrganisationName: organisation.Name);
            });

        _mocker.GetMock<IServiceIdsUniqueness>()
            .Setup(u => u.FindConflict(
                It.IsAny<Guid>(),
                It.IsAny<NewsShowChangeRequest>(),
                It.IsAny<IReadOnlySet<Guid>>()))
            .ReturnsAsync((Guid _, NewsShowChangeRequest _, IReadOnlySet<Guid>? excluded) =>
            {
                _lastServiceIdsExcluded = excluded;
                return _serviceIdConflict;
            });

        _mocker.GetMock<IChannelWideYouTubeClaimGuard>()
            .Setup(g => g.Check(
                It.IsAny<Guid>(),
                It.IsAny<ChannelWideYouTubeClaimKind>(),
                It.IsAny<string?>(),
                It.IsAny<string?>(),
                It.IsAny<bool>(),
                It.IsAny<IReadOnlySet<Guid>>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync((
                Guid _,
                ChannelWideYouTubeClaimKind _,
                string? _,
                string? _,
                bool _,
                IReadOnlySet<Guid>? excluded,
                CancellationToken _) =>
            {
                _lastChannelWideExcluded = excluded;
                return _channelWideConflict;
            });

        _mocker.GetMock<IPlayableSearchDocumentSwap>()
            .Setup(s => s.UploadAsync(It.IsAny<IReadOnlyList<EpisodeSearchRecord>>(), It.IsAny<CancellationToken>()))
            .Callback<IReadOnlyList<EpisodeSearchRecord>, CancellationToken>((documents, _) => _uploads.Add(documents))
            .ReturnsAsync(() => _searchUploadSucceeds);
        _mocker.GetMock<IPlayableSearchDocumentSwap>()
            .Setup(s => s.DeleteAsync(It.IsAny<IReadOnlyList<Guid>>(), It.IsAny<CancellationToken>()))
            .Callback<IReadOnlyList<Guid>, CancellationToken>((ids, _) => _deletedSearchBatches.Add(ids))
            .ReturnsAsync(() => _searchDeleteSucceeds);

        _mocker.GetMock<IShortnerService>()
            .Setup(s => s.Delete(It.IsAny<PodcastEpisode>()))
            .Callback<PodcastEpisode>(target => _shortLinkDeletes.Add(target.Episode.Id))
            .ReturnsAsync(() => new DeleteResult(true));
        _mocker.GetMock<IRedirectService>()
            .Setup(r => r.IsCatalogueRedirectSafe(It.IsAny<CatalogueRedirect>()))
            .ReturnsAsync(() => _redirectSafe);
        _mocker.GetMock<IRedirectService>()
            .Setup(r => r.CreateCatalogueRedirect(It.IsAny<CatalogueRedirect>()))
            .ReturnsAsync((CatalogueRedirect redirect) =>
            {
                if (_redirectWriteThrows)
                {
                    throw new InvalidOperationException("synthetic KV failure");
                }

                if (_redirectWriteRefused)
                {
                    return false;
                }

                // A KV put: the same key replaces the previous value.
                _redirects.RemoveAll(existing => existing.Key == redirect.Key);
                _redirects.Add(redirect);
                return true;
            });
        _mocker.GetMock<IRedirectService>()
            .Setup(r => r.RepointTvRedirects(It.IsAny<CatalogueRedirect>()))
            .ReturnsAsync((CatalogueRedirect moved) =>
            {
                _repoints.Add((moved, _redirects.Any(existing => existing.Key == moved.Key),
                    _tvEpisodeDeletes.Count + _deletedShows.Count));
                if (_repointThrows)
                {
                    throw new InvalidOperationException("synthetic KV failure");
                }

                return (IReadOnlyList<string>)[];
            });
        _mocker.Use<IParentIndexingLockStore>(_locks);
        _mocker.GetMock<TimeProvider>()
            .Setup(t => t.GetUtcNow())
            .Returns(new DateTimeOffset(DomainTestFixture.UtcToday, TimeSpan.Zero));
        _mocker.GetMock<ILogger<TvShowNewsShowMoveService>>();
    }

    private TvShow SeedShow(Action<TvShow>? configure = null)
    {
        var show = new TvShow(_fixture.CreateTitle()) { Id = _fixture.CreateGuid() };
        configure?.Invoke(show);
        _shows.Add(show);
        return show;
    }

    private NewsOrganisation CreateOrganisation(Action<NewsOrganisation>? configure = null)
    {
        var organisation = new NewsOrganisation(_fixture.CreateTitle()) { Id = _fixture.CreateGuid() };
        configure?.Invoke(organisation);
        _organisations.Add(organisation);
        return organisation;
    }

    private TvShowEpisode SeedEpisode(TvShow show, Action<TvShowEpisode>? configure = null)
    {
        var podcast = _fixture.CreatePodcast();
        var episode = CatalogueParentKindMapper.ToTvShowEpisode(
            _fixture.CreateStoredEpisodeWithYouTubeOnly(podcast), show);
        configure?.Invoke(episode);
        _tvEpisodes.Add(episode);
        return episode;
    }

    private Task<TvShowNewsShowMoveResult> Move(
        Guid tvShowId,
        Guid organisationId,
        string? newsShowName = null) =>
        _mocker.CreateInstance<TvShowNewsShowMoveService>().MoveAsync(
            new TvShowNewsShowMoveCommand(tvShowId, organisationId, newsShowName),
            CancellationToken.None);

    [Fact(DisplayName =
        "Reports made by moving a TV show under a news organisation are pushed to D1 at once, with a modifiedAt no older than the TV episode each replaces, so the Worker does not drop them as stale (#2132).")]
    public async Task move_pushes_reports_to_d1()
    {
        // Arrange
        var show = SeedShow();
        var organisation = CreateOrganisation();
        var sourceTimestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var episode = SeedEpisode(show, e => e.Timestamp = sourceTimestamp);

        // Act
        await Move(show.Id, organisation.Id);

        // Assert
        _mocker.GetMock<ID1SearchSyncClient>().Verify(c => c.UpsertDocuments(
            It.Is<IReadOnlyCollection<D1SearchDocument>>(documents => documents.Any(d =>
                d.Id == episode.Id.ToString() && d.ContentKind == SearchContentKind.NewsReport &&
                d.ModifiedAt >= sourceTimestamp * 1000)),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact(DisplayName =
        "Migrating a TV show saves news reports with the same ids under the target organisation carrying the new news show's id and name, switches their search documents to NewsReport, and deletes only that TV show's rows.")]
    public async Task move_preserves_guids_and_switches_kind()
    {
        // Arrange
        var show = SeedShow();
        var organisation = CreateOrganisation();
        var first = SeedEpisode(show);
        var second = SeedEpisode(show);
        var otherShow = SeedShow();
        SeedEpisode(otherShow);

        // Act
        var result = await Move(show.Id, organisation.Id);

        // Assert
        result.Status.Should().Be(TvShowNewsShowMoveStatus.Accepted);
        result.TvShowId.Should().Be(show.Id);
        result.NewsShowId.Should().NotBeNull();
        result.NewsShowName.Should().Be(show.Name);
        result.MovedReportIds.Should().BeEquivalentTo([first.Id, second.Id]);
        _reports.Should().HaveCount(2);
        _reports.Should().OnlyContain(report =>
            report.NewsOrganisationId == organisation.Id &&
            report.NewsShowId == result.NewsShowId!.Value &&
            report.NewsShowName == show.Name &&
            report.Removed == false);
        _uploads.Should().ContainSingle().Which.Should().OnlyContain(document =>
            document.ContentKind == SearchContentKind.NewsReport &&
            document.SeriesName == organisation.Name);
        _tvEpisodes.Should().HaveCount(1);
        _shows.Should().ContainSingle().Which.Id.Should().Be(otherShow.Id);
    }

    [Fact(DisplayName =
        "A TV show is never parented by a news organisation; a show that belongs to one is a NewsShow: moving a TV show creates a NewsShow under the target organisation, and the source TvShow serialises with no newsOrganisationId key.")]
    public async Task move_creates_news_show_under_target_org_and_source_tv_show_has_no_organisation_key()
    {
        // Arrange
        var show = SeedShow();
        var organisation = CreateOrganisation();
        SeedEpisode(show);
        var options = new RedditPodcastPoster.Persistence.Providers.JsonSerializerOptionsProvider()
            .GetJsonSerializerOptions();

        // Act
        var result = await Move(show.Id, organisation.Id);

        // Assert
        result.Status.Should().Be(TvShowNewsShowMoveStatus.Accepted);
        var newsShow = _newsShows.Should().ContainSingle().Subject;
        newsShow.Id.Should().Be(result.NewsShowId!.Value);
        newsShow.NewsOrganisationId.Should().Be(organisation.Id);
        var sourceJson = System.Text.Json.JsonSerializer.SerializeToNode(show, options)!.AsObject();
        sourceJson.ContainsKey("newsOrganisationId").Should().BeFalse();
    }

    [Fact(DisplayName =
        "The news show keeps the TV show's discovery indexing and latestReleased, so the hourly indexer keeps finding new playables.")]
    public async Task news_show_keeps_tv_indexing_and_latest_released()
    {
        // Arrange
        var show = SeedShow();
        show.Indexing = new RedditPodcastPoster.Models.Catalogue.CatalogueIndexingSource
        {
            IndexAllEpisodes = true
        };
        show.LatestReleased = DomainTestFixture.UtcDaysAgo(2);
        var organisation = CreateOrganisation();
        SeedEpisode(show);

        // Act
        var result = await Move(show.Id, organisation.Id, _fixture.CreateTitle());

        // Assert
        result.Status.Should().Be(TvShowNewsShowMoveStatus.Accepted);
        var newsShow = _newsShows.Should().ContainSingle().Subject;
        newsShow.Indexing.Should().NotBeNull();
        newsShow.LatestReleased.Should().Be(show.LatestReleased);
    }

    [Fact(DisplayName =
        "An empty news show name or a missing target organisation is a bad request and nothing is created or read back.")]
    public async Task invalid_request_is_bad_request()
    {
        // Arrange
        var show = SeedShow();
        var organisation = CreateOrganisation();
        SeedEpisode(show);

        // Act
        var blankName = await Move(show.Id, organisation.Id, "  ");
        var noOrganisation = await Move(show.Id, Guid.Empty);

        // Assert
        blankName.Status.Should().Be(TvShowNewsShowMoveStatus.BadRequest);
        noOrganisation.Status.Should().Be(TvShowNewsShowMoveStatus.BadRequest);
        _newsShows.Should().BeEmpty();
        _reports.Should().BeEmpty();
        _tvEpisodes.Should().ContainSingle();
    }

    [Fact(DisplayName =
        "An unknown TV show or an unknown target news organisation is not found and nothing is written.")]
    public async Task unknown_show_or_organisation_is_not_found()
    {
        // Arrange
        var show = SeedShow();
        var organisation = CreateOrganisation();
        SeedEpisode(show);

        // Act
        var unknownShow = await Move(_fixture.CreateGuid(), organisation.Id);
        var unknownOrganisation = await Move(show.Id, _fixture.CreateGuid());

        // Assert
        unknownShow.Status.Should().Be(TvShowNewsShowMoveStatus.NotFound);
        unknownOrganisation.Status.Should().Be(TvShowNewsShowMoveStatus.NotFound);
        _newsShows.Should().BeEmpty();
        _tvEpisodes.Should().ContainSingle();
    }

    [Fact(DisplayName =
        "A removed target news organisation cannot take a news show, because the show would vanish with it.")]
    public async Task removed_organisation_is_bad_request()
    {
        // Arrange
        var show = SeedShow();
        var organisation = CreateOrganisation(item => item.Removed = true);
        SeedEpisode(show);

        // Act
        var result = await Move(show.Id, organisation.Id);

        // Assert
        result.Status.Should().Be(TvShowNewsShowMoveStatus.BadRequest);
        _newsShows.Should().BeEmpty();
        _tvEpisodes.Should().ContainSingle();
    }

    [Fact(DisplayName =
        "When a news show with the name already exists under the organisation, the migration is a conflict and nothing is written, because reusing it would mix corpora.")]
    public async Task existing_news_show_name_is_conflict()
    {
        // Arrange
        var show = SeedShow();
        var organisation = CreateOrganisation();
        SeedEpisode(show);
        _newsShows.Add(new NewsShow(show.Name)
        {
            Id = _fixture.CreateGuid(),
            NewsOrganisationId = organisation.Id
        });

        // Act
        var result = await Move(show.Id, organisation.Id);

        // Assert
        result.Status.Should().Be(TvShowNewsShowMoveStatus.Conflict);
        _reports.Should().BeEmpty();
        _tvEpisodes.Should().ContainSingle();
        _shows.Should().ContainSingle();
    }

    [Fact(DisplayName =
        "When the search swap fails, the TV episode rows and the TV show are kept and the result is Failed, so the source is never lost before search points at the news reports.")]
    public async Task search_failure_keeps_tv_rows()
    {
        // Arrange
        var show = SeedShow();
        var organisation = CreateOrganisation();
        SeedEpisode(show);
        _searchUploadSucceeds = false;

        // Act
        var result = await Move(show.Id, organisation.Id);

        // Assert
        result.Status.Should().Be(TvShowNewsShowMoveStatus.Failed);
        _tvEpisodes.Should().ContainSingle();
        _shows.Should().ContainSingle();
        _shortLinkDeletes.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "Re-sending after a failed search swap resumes: the already saved news reports are reused, not saved twice, then search is swapped and the TV rows deleted.")]
    public async Task resend_after_search_failure_resumes()
    {
        // Arrange
        var show = SeedShow();
        var organisation = CreateOrganisation();
        SeedEpisode(show);
        _searchUploadSucceeds = false;
        var failed = await Move(show.Id, organisation.Id);
        failed.Status.Should().Be(TvShowNewsShowMoveStatus.Failed);
        var reportCount = _reports.Count;
        _searchUploadSucceeds = true;

        // Act
        var result = await Move(show.Id, organisation.Id);

        // Assert
        result.Status.Should().Be(TvShowNewsShowMoveStatus.Accepted);
        _reports.Should().HaveCount(reportCount);
        _uploads.Should().HaveCount(2);
        _tvEpisodes.Should().BeEmpty();
        _shows.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "When a film already has a TV episode's id (an interrupted move to film), the migration is a conflict and the TV rows are kept.")]
    public async Task film_with_episode_id_is_conflict()
    {
        // Arrange
        var show = SeedShow();
        var organisation = CreateOrganisation();
        var episode = SeedEpisode(show);
        _films.Add(new Film(episode.Title) { Id = episode.Id });

        // Act
        var result = await Move(show.Id, organisation.Id);

        // Assert
        result.Status.Should().Be(TvShowNewsShowMoveStatus.Conflict);
        _tvEpisodes.Should().ContainSingle();
        _shows.Should().ContainSingle();
    }

    [Fact(DisplayName =
        "A TV show with no episodes migrates to an empty news show, and the TV show document is still deleted.")]
    public async Task empty_tv_show_migrates()
    {
        // Arrange
        var show = SeedShow();
        var organisation = CreateOrganisation();

        // Act
        var result = await Move(show.Id, organisation.Id);

        // Assert
        result.Status.Should().Be(TvShowNewsShowMoveStatus.Accepted);
        result.MovedReportIds.Should().BeEmpty();
        _newsShows.Should().ContainSingle();
        _shows.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "When the source TV show indexing lease is held, migrating refuses with a retryable Conflict and creates or " +
        "deletes nothing (#1644).")]
    public async Task busy_tv_show_lease_is_retryable_conflict()
    {
        // Arrange
        var show = SeedShow();
        var organisation = CreateOrganisation();
        SeedEpisode(show);
        await _locks.TryAcquire(
            show.Id,
            DomainTestFixture.UtcToday,
            TimeSpan.FromMinutes(5),
            TvShowNewsShowMoveService.LockSource);

        // Act
        var result = await Move(show.Id, organisation.Id);

        // Assert
        result.Status.Should().Be(TvShowNewsShowMoveStatus.Conflict);
        result.Retryable.Should().BeTrue();
        _newsShows.Should().BeEmpty();
        _reports.Should().BeEmpty();
        _shows.Should().ContainSingle();
    }

    [Fact(DisplayName =
        "A TV show that still holds trailers is refused with Conflict before creating a NewsShow or writing any " +
        "reports (#1644).")]
    public async Task tv_show_with_trailers_refuses_with_conflict()
    {
        // Arrange
        var show = SeedShow(s => s.Trailers =
        [
            new TvShowTrailer
            {
                Id = _fixture.CreateGuid(),
                Title = _fixture.CreateTitle(),
                Url = new Uri($"https://www.youtube.com/watch?v={_fixture.CreateYouTubeId()}")
            }
        ]);
        var organisation = CreateOrganisation();

        // Act
        var result = await Move(show.Id, organisation.Id);

        // Assert
        result.Status.Should().Be(TvShowNewsShowMoveStatus.Conflict);
        _newsShows.Should().BeEmpty();
        _reports.Should().BeEmpty();
        _shows.Should().ContainSingle();
    }

    [Theory(DisplayName =
        "When creating the target news show is refused because its name is a live newsshow/ redirect source (RedirectConflict, not retryable) or the redirect store cannot be read (RedirectCheckUnavailable, retryable, as Busy), the move returns Conflict carrying the create's message and nothing is moved: no tv/ redirect written, no repoint, no TV row or episode deleted, no news report saved (#1768).")]
    [InlineData(NewsShowCreateStatus.RedirectConflict, false)]
    [InlineData(NewsShowCreateStatus.RedirectCheckUnavailable, true)]
    public async Task redirect_refused_news_show_create_moves_nothing_and_maps_to_conflict(
        NewsShowCreateStatus status, bool retryable)
    {
        // Arrange
        var show = SeedShow();
        SeedEpisode(show);
        var organisation = CreateOrganisation();
        var message = _fixture.Create<string>();
        _mocker.GetMock<INewsShowService>()
            .Setup(s => s.CreateAsync(It.IsAny<NewsShowCreateCommand>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new NewsShowCreateResult(status, Error: message));

        // Act
        var result = await Move(show.Id, organisation.Id);

        // Assert
        result.Status.Should().Be(TvShowNewsShowMoveStatus.Conflict);
        result.Error.Should().Be(message);
        result.Retryable.Should().Be(retryable);
        _redirects.Should().BeEmpty();
        _repoints.Should().BeEmpty();
        _tvEpisodeDeletes.Should().BeEmpty();
        _deletedShows.Should().BeEmpty();
        _tvEpisodes.Should().HaveCount(1);
        _shows.Should().ContainSingle();
        _reports.Should().BeEmpty();
        _newsShows.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "When the TV show's indexing conflicts with another parent on service IDs or channel-wide YouTube claims, " +
        "the migration refuses with Conflict before CreateAsync; the source TV show (and an interrupted move " +
        "NewsShow) are excluded so the show never conflicts with itself (#1644).")]
    public async Task indexing_conflicts_refuse_before_create_and_exclude_self_and_resumed_show()
    {
        // Arrange
        var show = SeedShow(s => s.Indexing = new CatalogueIndexingSource
        {
            YouTubeChannelId = _fixture.CreateYouTubeChannelId()
        });
        var organisation = CreateOrganisation();
        var resumedShow = new NewsShow(show.Name)
        {
            Id = _fixture.CreateGuid(),
            NewsOrganisationId = organisation.Id,
            NewsOrganisationName = organisation.Name,
            MigratedFromTvShowId = show.Id
        };
        _newsShows.Add(resumedShow);
        _serviceIdConflict = new ServiceIdConflict("youTubeChannelId", "Already owned", [_fixture.CreateGuid()]);

        // Act
        var idBlocked = await Move(show.Id, organisation.Id);
        _serviceIdConflict = null;
        _channelWideConflict = new ChannelWideYouTubeClaimConflict(
            show.Indexing!.YouTubeChannelId!, [_fixture.CreateGuid()]);
        var claimBlocked = await Move(show.Id, organisation.Id);

        // Assert
        idBlocked.Status.Should().Be(TvShowNewsShowMoveStatus.Conflict);
        _lastServiceIdsExcluded.Should().Contain([show.Id, resumedShow.Id]);
        claimBlocked.Status.Should().Be(TvShowNewsShowMoveStatus.Conflict);
        _lastChannelWideExcluded.Should().Contain([show.Id, resumedShow.Id]);
        _mocker.GetMock<INewsShowService>().Verify(
            s => s.CreateAsync(It.IsAny<NewsShowCreateCommand>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact(DisplayName =
        "Migrating a Removed TV show preserves Removed, IndexRemoved, and KnownTerms on the NewsShow and reports " +
        "(ParentRemoved=true), deletes excluded/removed reports from search instead of uploading them, and keeps TV " +
        "rows when search DeleteAsync fails (#1644).")]
    public async Task removed_tv_show_preserves_flags_deletes_from_search_and_keeps_tv_rows_on_delete_failure()
    {
        // Arrange
        var show = SeedShow(s =>
        {
            s.Removed = true;
            s.IndexRemoved = true;
            s.KnownTerms = ["alpha", "beta"];
        });
        var organisation = CreateOrganisation();
        var episode = SeedEpisode(show);
        _searchDeleteSucceeds = false;

        // Act (first attempt fails on DeleteAsync)
        var failed = await Move(show.Id, organisation.Id);

        // Assert
        failed.Status.Should().Be(TvShowNewsShowMoveStatus.Failed);
        _tvEpisodes.Should().ContainSingle();
        _shows.Should().ContainSingle();
        var newsShow = _newsShows.Should().ContainSingle().Subject;
        newsShow.Removed.Should().BeTrue();
        newsShow.IndexRemoved.Should().BeTrue();
        newsShow.KnownTerms.Should().Equal("alpha", "beta");
        newsShow.MigratedFromTvShowId.Should().Be(show.Id);
        var savedReport = _reports.Should().ContainSingle().Subject;
        savedReport.ParentRemoved.Should().BeTrue();
        _uploads.Should().BeEmpty();
        _deletedSearchBatches.Should().ContainSingle().Which.Should().Equal(episode.Id);

        // Act (retry after DeleteAsync succeeds)
        _searchDeleteSucceeds = true;
        var resumed = await Move(show.Id, organisation.Id);

        // Assert
        resumed.Status.Should().Be(TvShowNewsShowMoveStatus.Accepted);
        _tvEpisodes.Should().BeEmpty();
        _shows.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "Re-sending after a post-CreateAsync crash (with zero episodes, or before any reports were written) resumes " +
        "via MigratedFromTvShowId, backfills only unset fields without overwriting edited show indexing, and " +
        "re-projects any existing report (#1644).")]
    public async Task interrupted_move_resumes_when_empty_or_pre_report_and_does_not_overwrite_show_indexing()
    {
        // Arrange
        var show = SeedShow(s =>
        {
            s.Indexing = new CatalogueIndexingSource { YouTubeChannelId = _fixture.CreateYouTubeChannelId() };
            s.LatestReleased = DomainTestFixture.UtcDaysAgo(3);
        });
        var organisation = CreateOrganisation();
        var customisedIndexing = new CatalogueIndexingSource { YouTubeChannelId = _fixture.CreateYouTubeChannelId() };
        var existingNewsShow = new NewsShow(show.Name)
        {
            Id = _fixture.CreateGuid(),
            NewsOrganisationId = organisation.Id,
            NewsOrganisationName = organisation.Name,
            MigratedFromTvShowId = show.Id,
            Indexing = customisedIndexing
        };
        _newsShows.Add(existingNewsShow);

        // Act
        var result = await Move(show.Id, organisation.Id);

        // Assert
        result.Status.Should().Be(TvShowNewsShowMoveStatus.Accepted);
        result.NewsShowId.Should().Be(existingNewsShow.Id);
        existingNewsShow.Indexing.Should().BeSameAs(customisedIndexing);
        existingNewsShow.LatestReleased.Should().Be(show.LatestReleased);
        _shows.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "Moving a TV show to a news show writes the KV redirect 'tv/{old TV show name}' -> 'news/{organisation}/{news show}' (the value the website reads), and only that one.")]
    public async Task move_writes_the_tv_redirect_to_the_nested_news_show_path()
    {
        // Arrange
        var show = SeedShow();
        var organisation = CreateOrganisation();
        SeedEpisode(show);

        // Act
        var result = await Move(show.Id, organisation.Id, "Synthetic News Show ");

        // Assert
        result.Status.Should().Be(TvShowNewsShowMoveStatus.Accepted);
        var redirect = _redirects.Should().ContainSingle().Subject;
        redirect.Kind.Should().Be(CatalogueRedirectKind.TvShowToNewsShow);
        redirect.Key.Should().Be($"tv/{show.Name}");
        redirect.NewName.Should().Be($"news/{organisation.Name}/Synthetic News Show");
    }

    [Theory(DisplayName =
        "A move that is refused or fails before the TV rows go (unknown TV show, unknown or removed organisation, news show name clash, trailers, watch links, search failure) writes no tv redirect.")]
    [InlineData("unknown-tv-show")]
    [InlineData("unknown-organisation")]
    [InlineData("removed-organisation")]
    [InlineData("name-clash")]
    [InlineData("trailers")]
    [InlineData("watch-links")]
    [InlineData("search-failure")]
    public async Task refused_move_writes_no_redirect(string scenario)
    {
        // Arrange
        var organisation = CreateOrganisation(o => o.Removed = scenario == "removed-organisation");
        var show = SeedShow(s =>
        {
            if (scenario == "trailers")
            {
                s.Trailers = [new TvShowTrailer { Id = _fixture.CreateGuid(), Url = new Uri("https://example.test/trailer") }];
            }

            // A news show cannot hold them, so the move would drop them (RPP #1895).
            if (scenario == "watch-links")
            {
                s.Services = new Dictionary<string, ServiceLink>
                {
                    ["netflix"] = new() { Url = new Uri("https://www.netflix.com/title/81000001") }
                };
            }
        });
        SeedEpisode(show);
        if (scenario == "name-clash")
        {
            _newsShows.Add(new NewsShow(show.Name) { Id = _fixture.CreateGuid(), NewsOrganisationId = organisation.Id });
        }

        _searchUploadSucceeds = scenario != "search-failure";
        var showId = scenario == "unknown-tv-show" ? _fixture.CreateGuid() : show.Id;
        var organisationId = scenario == "unknown-organisation" ? _fixture.CreateGuid() : organisation.Id;

        // Act
        var result = await Move(showId, organisationId);

        // Assert
        result.Status.Should().NotBe(TvShowNewsShowMoveStatus.Accepted);
        _redirects.Should().BeEmpty();
        _mocker.GetMock<IRedirectService>().Verify(
            r => r.CreateCatalogueRedirect(It.IsAny<CatalogueRedirect>()), Times.Never);
    }

    [Fact(DisplayName =
        "A re-send after the move completed, or after a failed redirect write, ends with exactly one identical tv redirect: the KV put is idempotent and the retry never duplicates or corrupts it.")]
    public async Task retry_leaves_one_identical_redirect()
    {
        // Arrange
        var show = SeedShow();
        var organisation = CreateOrganisation();
        SeedEpisode(show);
        _redirectWriteThrows = true;
        var failed = await Move(show.Id, organisation.Id);
        failed.Status.Should().Be(TvShowNewsShowMoveStatus.Failed);
        _redirectWriteThrows = false;

        // Act
        var resumed = await Move(show.Id, organisation.Id);
        var resent = await Move(show.Id, organisation.Id);

        // Assert
        resumed.Status.Should().Be(TvShowNewsShowMoveStatus.Accepted);
        resent.Status.Should().Be(TvShowNewsShowMoveStatus.NotFound);
        _redirects.Should().ContainSingle().Which.Should().BeEquivalentTo(
            CatalogueRedirect.TvShowToNewsShow(show.Name, organisation.Name, show.Name));
        _newsShows.Should().ContainSingle();
    }

    [Theory(DisplayName =
        "When the redirect write fails (KV throws, or the write is refused) the move is Failed, not Accepted, and every TV row is kept so a re-send resumes.")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task redirect_write_failure_is_not_success_and_keeps_tv_rows(bool throws)
    {
        // Arrange
        var show = SeedShow();
        var organisation = CreateOrganisation();
        SeedEpisode(show);
        _redirectWriteThrows = throws;
        _redirectWriteRefused = !throws;

        // Act
        var result = await Move(show.Id, organisation.Id);

        // Assert
        result.Status.Should().Be(TvShowNewsShowMoveStatus.Failed);
        _tvEpisodes.Should().ContainSingle();
        _tvEpisodeDeletes.Should().BeEmpty();
        _shows.Should().ContainSingle();
        _deletedShows.Should().BeEmpty();
        _shortLinkDeletes.Should().BeEmpty();
        _redirects.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "A tv redirect that would loop (a redirect already starts at 'news/{organisation}/{show}') refuses the move with Conflict before anything is created or written.")]
    public async Task looping_redirect_refuses_before_anything_is_written()
    {
        // Arrange
        var show = SeedShow();
        var organisation = CreateOrganisation();
        SeedEpisode(show);
        _redirectSafe = false;

        // Act
        var result = await Move(show.Id, organisation.Id);

        // Assert
        result.Status.Should().Be(TvShowNewsShowMoveStatus.Conflict);
        _mocker.GetMock<IRedirectService>().Verify(r => r.IsCatalogueRedirectSafe(It.Is<CatalogueRedirect>(redirect =>
            redirect.Key == $"tv/{show.Name}" &&
            redirect.NewName == $"news/{organisation.Name}/{show.Name}" &&
            redirect.NewKey == $"news/{organisation.Name}/{show.Name}")), Times.Once);
        _newsShows.Should().BeEmpty();
        _reports.Should().BeEmpty();
        _redirects.Should().BeEmpty();
        _shows.Should().ContainSingle();
    }

    [Fact(DisplayName =
        "A news organisation or news show name containing '/' is refused with BadRequest before anything is written, because the site's /news/{organisation}/{show} route and the redirect value cannot address it.")]
    public async Task slash_in_a_target_name_is_refused()
    {
        // Arrange
        var show = SeedShow();
        var organisation = CreateOrganisation();
        var slashOrganisation = CreateOrganisation(o => o.Name = "Synthetic/Org");

        // Act
        var slashShow = await Move(show.Id, organisation.Id, "Synthetic/Show");
        var slashOrg = await Move(show.Id, slashOrganisation.Id);

        // Assert
        slashShow.Status.Should().Be(TvShowNewsShowMoveStatus.BadRequest);
        slashOrg.Status.Should().Be(TvShowNewsShowMoveStatus.BadRequest);
        _newsShows.Should().BeEmpty();
        _redirects.Should().BeEmpty();
        _shows.Should().ContainSingle();
    }

    [Fact(DisplayName =
        "A TV show has no parent news organisation (a show that belongs to one is a news show), so the move takes the target organisation from the command and the redirect names that organisation, never one read from the TV show.")]
    public async Task redirect_names_the_target_organisation_from_the_command()
    {
        // Arrange
        var show = SeedShow();
        var other = CreateOrganisation();
        var target = CreateOrganisation();

        // Act
        await Move(show.Id, target.Id);

        // Assert
        _redirects.Should().ContainSingle().Which.NewName.Should().StartWith($"news/{target.Name}/");
        _redirects[0].NewName.Should().NotContain(other.Name);
    }

    [Fact(DisplayName =
        "An old TV show name containing '/' is refused with BadRequest before anything is created or written, because the key 'tv/{old}' is unreachable on the website (its route segment is one name).")]
    public async Task slash_in_the_old_tv_show_name_is_refused()
    {
        // Arrange
        var show = SeedShow(s => s.Name = "Synthetic/Old");
        var organisation = CreateOrganisation();
        SeedEpisode(show);

        // Act
        var result = await Move(show.Id, organisation.Id, "Synthetic News Show");

        // Assert
        result.Status.Should().Be(TvShowNewsShowMoveStatus.BadRequest);
        _newsShows.Should().BeEmpty();
        _reports.Should().BeEmpty();
        _redirects.Should().BeEmpty();
        _shows.Should().ContainSingle();
    }

    [Fact(DisplayName =
        "A cancelled move is not reported as a failed redirect write: cancellation during the KV write propagates, the TV rows are kept, and no redirect is recorded.")]
    public async Task cancellation_during_the_redirect_write_propagates()
    {
        // Arrange
        var show = SeedShow();
        var organisation = CreateOrganisation();
        SeedEpisode(show);
        _mocker.GetMock<IRedirectService>()
            .Setup(r => r.CreateCatalogueRedirect(It.IsAny<CatalogueRedirect>()))
            .ThrowsAsync(new OperationCanceledException());

        // Act
        var act = () => Move(show.Id, organisation.Id);

        // Assert
        await act.Should().ThrowAsync<OperationCanceledException>();
        _tvEpisodes.Should().ContainSingle();
        _shows.Should().ContainSingle();
        _redirects.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "After writing tv/{old} -> news/{organisation}/{show}, the move repoints every earlier tv/* key that names the old TV show to that same news value, and does so before any TV row is deleted (#1774).")]
    public async Task move_repoints_earlier_tv_redirects_before_deleting_tv_rows()
    {
        // Arrange
        var show = SeedShow();
        var organisation = CreateOrganisation();
        SeedEpisode(show);

        // Act
        var result = await Move(show.Id, organisation.Id);

        // Assert
        result.Status.Should().Be(TvShowNewsShowMoveStatus.Accepted);
        var repoint = _repoints.Should().ContainSingle().Subject;
        repoint.Moved.Should().BeEquivalentTo(
            CatalogueRedirect.TvShowToNewsShow(show.Name, organisation.Name, show.Name));
        repoint.RedirectWritten.Should().BeTrue("the moved key is written first");
        repoint.DeletedTvRows.Should().Be(0, "repointing happens before any TV row is deleted");
    }

    [Fact(DisplayName =
        "When repointing the earlier tv redirects fails, the move is Failed, not Accepted, every TV row is kept, and a re-send resumes and completes (the repoint is idempotent).")]
    public async Task repoint_failure_keeps_tv_rows_and_a_resend_completes()
    {
        // Arrange
        var show = SeedShow();
        var organisation = CreateOrganisation();
        SeedEpisode(show);
        _repointThrows = true;

        // Act
        var failed = await Move(show.Id, organisation.Id);
        var keptEpisodes = _tvEpisodes.Count;
        var keptShows = _shows.Count;
        _repointThrows = false;
        var resumed = await Move(show.Id, organisation.Id);

        // Assert
        failed.Status.Should().Be(TvShowNewsShowMoveStatus.Failed);
        keptEpisodes.Should().Be(1);
        keptShows.Should().Be(1);
        resumed.Status.Should().Be(TvShowNewsShowMoveStatus.Accepted);
        _repoints.Should().HaveCount(2);
        _shows.Should().BeEmpty();
        _newsShows.Should().ContainSingle();
    }

    [Fact(DisplayName =
        "A refused move (the tv redirect would loop) repoints nothing, because it stops before anything is created or written.")]
    public async Task refused_move_repoints_nothing()
    {
        // Arrange
        var show = SeedShow();
        var organisation = CreateOrganisation();
        _redirectSafe = false;

        // Act
        var result = await Move(show.Id, organisation.Id);

        // Assert
        result.Status.Should().Be(TvShowNewsShowMoveStatus.Conflict);
        _repoints.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "A move whose tv/{old} write itself failed never repoints the earlier tv redirects, so no chain key points at a news value that was not written.")]
    public async Task failed_redirect_write_does_not_repoint()
    {
        // Arrange
        var show = SeedShow();
        var organisation = CreateOrganisation();
        _redirectWriteThrows = true;

        // Act
        var result = await Move(show.Id, organisation.Id);

        // Assert
        result.Status.Should().Be(TvShowNewsShowMoveStatus.Failed);
        _repoints.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "A cancelled move is not reported as a failed repoint: cancellation while repointing propagates and the TV rows are kept.")]
    public async Task cancellation_during_the_repoint_propagates()
    {
        // Arrange
        var show = SeedShow();
        var organisation = CreateOrganisation();
        SeedEpisode(show);
        _mocker.GetMock<IRedirectService>()
            .Setup(r => r.RepointTvRedirects(It.IsAny<CatalogueRedirect>()))
            .ThrowsAsync(new OperationCanceledException());

        // Act
        var act = () => Move(show.Id, organisation.Id);

        // Assert
        await act.Should().ThrowAsync<OperationCanceledException>();
        _tvEpisodes.Should().ContainSingle();
        _shows.Should().ContainSingle();
        _tvEpisodeDeletes.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "Moving a TV show under a news organisation hands each TV episode\u0027s audit log to its report (#2194).")]
    public async Task show_move_carries_audit_log()
    {
        // Arrange
        var show = SeedShow();
        var organisation = CreateOrganisation();
        List<AuditRecord> earlier = [new AuditRecord { At = DateTime.UtcNow.AddDays(-1), Op = "update" }];
        SeedEpisode(show, item => item.AuditLog = earlier);
        var saved = new List<NewsReport>();
        _mocker.GetMock<INewsReportRepository>()
            .Setup(r => r.Save(It.IsAny<IEnumerable<NewsReport>>()))
            .Callback<IEnumerable<NewsReport>>(saved.AddRange)
            .Returns(Task.CompletedTask);

        // Act
        await Move(show.Id, organisation.Id);

        // Assert
        var report = saved.Should().ContainSingle().Subject;
        report.MovedFrom.Should().NotBeNull();
        report.MovedFrom!.Log.Should().BeEquivalentTo(earlier);
        report.MovedFrom.FromParentId.Should().Be(show.Id);
    }
}
