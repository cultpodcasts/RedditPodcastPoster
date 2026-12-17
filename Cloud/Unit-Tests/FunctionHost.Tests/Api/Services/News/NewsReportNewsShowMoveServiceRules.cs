using System.Linq.Expressions;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Moq;
using Moq.AutoMock;
using Api.Models;
using Api.Services.News;
using RedditPodcastPoster.EntitySearchIndexer.D1Search;
using RedditPodcastPoster.EntitySearchIndexer.Extensions;
using RedditPodcastPoster.EntitySearchIndexer.Services;
using RedditPodcastPoster.Episodes.TestSupport.Fakes;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.Models.Catalogue;
using RedditPodcastPoster.Models.Episodes;
using RedditPodcastPoster.Models.Films;
using RedditPodcastPoster.Models.News;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using RedditPodcastPoster.Search.Models;
using Xunit;

namespace FunctionHost.Tests.Api.Services.News;

/// <summary>#1644: Move news reports onto a news show or to the desk, keeping ids, same-org patch vs cross-org move.</summary>
public class NewsReportNewsShowMoveServiceRules
{
    private readonly DomainTestFixture _fixture = new();
    private readonly AutoMocker _mocker = new();
    private readonly List<NewsReport> _reports = [];
    private readonly List<NewsReport> _savedReports = [];
    private readonly List<NewsOrganisation> _organisations = [];
    private readonly List<NewsShow> _newsShows = [];
    private readonly List<Film> _films = [];
    private readonly List<(Guid NewsShowId, DateTime LatestReleased)> _raises = [];
    private readonly List<EpisodeSearchRecord> _uploaded = [];
    private readonly List<Guid> _deletedSearchIds = [];
    private bool _searchUploadSucceeds = true;
    private bool _searchDeleteSucceeds = true;
    private readonly InMemoryParentIndexingLockStore _locks = new();
    private readonly List<Guid> _organisationMovedIds = [];

    public NewsReportNewsShowMoveServiceRules()
    {
        var shows = _mocker.GetMock<INewsShowRepository>();
        shows
            .Setup(r => r.GetNewsShow(It.IsAny<Guid>()))
            .ReturnsAsync((Guid id) => _newsShows.SingleOrDefault(show => show.Id == id));
        shows
            .Setup(r => r.RaiseLatestReleased(It.IsAny<Guid>(), It.IsAny<DateTime>()))
            .Callback<Guid, DateTime>((id, released) => _raises.Add((id, released)))
            .ReturnsAsync((Guid id, DateTime _) => _newsShows.Any(show => show.Id == id));

        _mocker.GetMock<INewsOrganisationRepository>()
            .Setup(r => r.GetNewsOrganisation(It.IsAny<Guid>()))
            .ReturnsAsync((Guid id) => _organisations.SingleOrDefault(item => item.Id == id));

        var reports = _mocker.GetMock<INewsReportRepository>();
        reports
            .Setup(r => r.GetAllBy(It.IsAny<Expression<Func<NewsReport, bool>>>()))
            .Returns((Expression<Func<NewsReport, bool>> selector) =>
                _reports.Where(selector.Compile()).ToAsyncEnumerable());
        reports
            .Setup(r => r.GetByNewsOrganisationId(
                It.IsAny<Guid>(), It.IsAny<Expression<Func<NewsReport, bool>>>()))
            .Returns((Guid organisationId, Expression<Func<NewsReport, bool>> selector) =>
                _reports.Where(report => report.NewsOrganisationId == organisationId)
                    .Where(selector.Compile()).ToAsyncEnumerable());
        reports
            .Setup(r => r.GetNewsReport(It.IsAny<Guid>(), It.IsAny<Guid>()))
            .ReturnsAsync((Guid organisationId, Guid reportId) => _reports.SingleOrDefault(
                item => item.NewsOrganisationId == organisationId && item.Id == reportId));
        reports
            .Setup(r => r.Save(It.IsAny<NewsReport>()))
            .Callback<NewsReport>(report =>
            {
                lock (_savedReports)
                {
                    _savedReports.Add(report);
                }
            })
            .Returns(Task.CompletedTask);

        _mocker.GetMock<ITvShowEpisodeRepository>()
            .Setup(r => r.GetAllBy(It.IsAny<Expression<Func<RedditPodcastPoster.Models.TvShows.TvShowEpisode, bool>>>()))
            .Returns((Expression<Func<RedditPodcastPoster.Models.TvShows.TvShowEpisode, bool>> selector) =>
                new List<RedditPodcastPoster.Models.TvShows.TvShowEpisode>().ToAsyncEnumerable());

        _mocker.GetMock<IFilmRepository>()
            .Setup(r => r.GetAllBy(It.IsAny<Expression<Func<Film, bool>>>()))
            .Returns((Expression<Func<Film, bool>> selector) =>
                _films.Where(selector.Compile()).ToAsyncEnumerable());

        _mocker.GetMock<INewsReportOrganisationMoveService>()
            .Setup(s => s.MoveAsync(
                It.IsAny<NewsReportOrganisationMoveCommand>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((NewsReportOrganisationMoveCommand command, CancellationToken _) =>
            {
                var moved = new List<Guid>();
                foreach (var id in command.ReportIds ?? [])
                {
                    var report = _reports.Single(item => item.Id == id);
                    _reports.Remove(report);
                    var target = _organisations.Single(item => item.Id == command.TargetNewsOrganisationId);
                    report.SetNewsOrganisationProperties(target);
                    _reports.Add(report);
                    moved.Add(id);
                }

                _organisationMovedIds.AddRange(moved);
                return new NewsReportOrganisationMoveResult(
                    NewsReportOrganisationMoveStatus.Accepted,
                    command.SourceNewsOrganisationId,
                    command.TargetNewsOrganisationId,
                    MovedReportIds: moved);
            });

        _mocker.GetMock<IPlayableSearchDocumentSwap>()
            .Setup(s => s.UploadAsync(It.IsAny<IReadOnlyList<EpisodeSearchRecord>>(), It.IsAny<CancellationToken>()))
            .Callback<IReadOnlyList<EpisodeSearchRecord>, CancellationToken>((docs, _) => _uploaded.AddRange(docs))
            .ReturnsAsync(() => _searchUploadSucceeds);
        _mocker.GetMock<IPlayableSearchDocumentSwap>()
            .Setup(s => s.DeleteAsync(It.IsAny<IReadOnlyList<Guid>>(), It.IsAny<CancellationToken>()))
            .Callback<IReadOnlyList<Guid>, CancellationToken>((ids, _) => _deletedSearchIds.AddRange(ids))
            .ReturnsAsync(() => _searchDeleteSucceeds);
        _mocker.Use<IParentIndexingLockStore>(_locks);
        _mocker.GetMock<TimeProvider>()
            .Setup(t => t.GetUtcNow())
            .Returns(new DateTimeOffset(DomainTestFixture.UtcToday, TimeSpan.Zero));
        _mocker.GetMock<ILogger<NewsReportNewsShowMoveService>>();
    }

    private NewsOrganisation CreateOrganisation(Action<NewsOrganisation>? configure = null)
    {
        var organisation = new NewsOrganisation(_fixture.CreateTitle()) { Id = _fixture.CreateGuid() };
        configure?.Invoke(organisation);
        _organisations.Add(organisation);
        return organisation;
    }

    private NewsShow SeedShow(NewsOrganisation organisation, Action<NewsShow>? configure = null)
    {
        var show = new NewsShow(_fixture.CreateTitle())
        {
            Id = _fixture.CreateGuid(),
            NewsOrganisationId = organisation.Id,
            NewsOrganisationName = organisation.Name
        };
        configure?.Invoke(show);
        _newsShows.Add(show);
        return show;
    }

    private NewsReport SeedReport(NewsOrganisation organisation, Action<NewsReport>? configure = null)
    {
        var podcast = _fixture.CreatePodcast();
        var report = CatalogueParentKindMapper.ToNewsReport(
            _fixture.CreateStoredEpisodeWithYouTubeOnly(podcast), organisation);
        configure?.Invoke(report);
        _reports.Add(report);
        return report;
    }

    private Task<NewsReportNewsShowMoveResult> Move(Guid? targetShowId, IEnumerable<Guid> reportIds) =>
        _mocker.CreateInstance<NewsReportNewsShowMoveService>().MoveAsync(
            new NewsReportNewsShowMoveCommand(targetShowId, reportIds.ToList()),
            CancellationToken.None);

    private List<D1SearchDocument> CaptureD1Upserts()
    {
        var upserted = new List<D1SearchDocument>();
        _mocker.GetMock<ID1SearchSyncClient>()
            .Setup(c => c.UpsertDocuments(It.IsAny<IReadOnlyCollection<D1SearchDocument>>(), It.IsAny<CancellationToken>()))
            .Callback<IReadOnlyCollection<D1SearchDocument>, CancellationToken>((documents, _) => upserted.AddRange(documents))
            .ReturnsAsync(D1SearchSyncResult.Empty);
        return upserted;
    }

    [Fact(DisplayName =
        "A show-only report move (same organisation, same search terms, so no Azure push) upserts the report's D1 document with newsShowId and newsShowName, so D1 does not wait for the hourly change feed (#1875).")]
    public async Task show_only_move_upserts_d1_document_with_show_fields()
    {
        // Arrange
        var organisation = CreateOrganisation();
        var show = SeedShow(organisation);
        var report = SeedReport(organisation);
        var upserted = CaptureD1Upserts();

        // Act
        var result = await Move(show.Id, [report.Id]);

        // Assert
        result.Status.Should().Be(NewsReportNewsShowMoveStatus.Accepted);
        var document = upserted.Should().ContainSingle().Subject;
        document.Id.Should().Be(report.Id.ToString());
        document.NewsShowId.Should().Be(show.Id.ToString());
        document.NewsShowName.Should().Be(show.Name);
    }

    [Fact(DisplayName =
        "Clearing a report's show upserts its D1 document with null newsShowId and newsShowName (#1875).")]
    public async Task clearing_show_upserts_d1_document_with_nulls()
    {
        // Arrange
        var organisation = CreateOrganisation();
        var show = SeedShow(organisation);
        var report = SeedReport(organisation, item => item.SetNewsShowProperties(show));
        var upserted = CaptureD1Upserts();

        // Act
        var result = await Move(null, [report.Id]);

        // Assert
        result.Status.Should().Be(NewsReportNewsShowMoveStatus.Accepted);
        var document = upserted.Should().ContainSingle().Subject;
        document.Id.Should().Be(report.Id.ToString());
        document.NewsShowId.Should().BeNull();
        document.NewsShowName.Should().BeNull();
    }

    [Theory(DisplayName =
        "A D1 sync failure (a failed result or a thrown exception) does not fail a report show move: it stays Accepted with the reports saved (#1875).")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task d1_failure_does_not_fail_the_move(bool throws)
    {
        // Arrange
        var organisation = CreateOrganisation();
        var show = SeedShow(organisation);
        var report = SeedReport(organisation);
        var client = _mocker.GetMock<ID1SearchSyncClient>();
        var setup = client.Setup(c => c.UpsertDocuments(
            It.IsAny<IReadOnlyCollection<D1SearchDocument>>(), It.IsAny<CancellationToken>()));
        if (throws)
        {
            setup.ThrowsAsync(new HttpRequestException("D1 unreachable"));
        }
        else
        {
            setup.ReturnsAsync(new D1SearchSyncResult(0, 0,
                [new D1SearchSyncFailure(report.Id.ToString(), D1SearchSyncOperation.Upsert, 1, "HTTP 503", DateTime.UtcNow)]));
        }

        // Act
        var result = await Move(show.Id, [report.Id]);

        // Assert
        result.Status.Should().Be(NewsReportNewsShowMoveStatus.Accepted);
        result.MovedReportIds.Should().BeEquivalentTo([report.Id]);
        _savedReports.Should().ContainSingle();
    }

    [Fact(DisplayName =
        "Moving reports of the show's own organisation onto the show patches their newsShowId and newsShowName in place, keeps ids, raises latestReleased for a newer report, and never calls the organisation move.")]
    public async Task same_organisation_reports_are_field_patched()
    {
        // Arrange
        var organisation = CreateOrganisation();
        var show = SeedShow(organisation);
        var first = SeedReport(organisation);
        var second = SeedReport(organisation);

        // Act
        var result = await Move(show.Id, [first.Id, second.Id]);

        // Assert
        result.Status.Should().Be(NewsReportNewsShowMoveStatus.Accepted);
        result.MovedReportIds.Should().BeEquivalentTo([first.Id, second.Id]);
        result.AlreadyMovedReportIds.Should().BeEmpty();
        _savedReports.Should().HaveCount(2);
        _savedReports.Should().OnlyContain(report =>
            report.NewsShowId == show.Id && report.NewsShowName == show.Name);
        _organisationMovedIds.Should().BeEmpty();
        _raises.Should().ContainSingle().Which.NewsShowId.Should().Be(show.Id);
    }

    [Fact(DisplayName =
        "Moving a report from another organisation moves the organisation first, then the target copy carries the show's fields, so no report ends up with two partitions.")]
    public async Task cross_organisation_reports_move_first_then_attach()
    {
        // Arrange
        var target = CreateOrganisation();
        var show = SeedShow(target);
        var source = CreateOrganisation();
        var report = SeedReport(source);

        // Act
        var result = await Move(show.Id, [report.Id]);

        // Assert
        result.Status.Should().Be(NewsReportNewsShowMoveStatus.Accepted);
        result.MovedReportIds.Should().ContainSingle().Which.Should().Be(report.Id);
        _organisationMovedIds.Should().ContainSingle().Which.Should().Be(report.Id);
        var saved = _savedReports.Should().ContainSingle().Subject;
        saved.NewsOrganisationId.Should().Be(target.Id);
        saved.NewsShowId.Should().Be(show.Id);
        saved.NewsShowName.Should().Be(show.Name);
        _reports.Should().ContainSingle().Which.NewsOrganisationId.Should().Be(target.Id);
    }

    [Fact(DisplayName =
        "A report already carrying the target show is reported as already moved and never re-saved, so a re-send is idempotent.")]
    public async Task already_moved_reports_are_not_re_saved()
    {
        // Arrange
        var organisation = CreateOrganisation();
        var show = SeedShow(organisation);
        var alreadyThere = SeedReport(organisation, report => report.SetNewsShowProperties(show));
        var fresh = SeedReport(organisation);

        // Act
        var result = await Move(show.Id, [alreadyThere.Id, fresh.Id]);

        // Assert
        result.Status.Should().Be(NewsReportNewsShowMoveStatus.Accepted);
        result.AlreadyMovedReportIds.Should().ContainSingle().Which.Should().Be(alreadyThere.Id);
        result.MovedReportIds.Should().ContainSingle().Which.Should().Be(fresh.Id);
        _savedReports.Should().ContainSingle().Which.Id.Should().Be(fresh.Id);
    }

    [Fact(DisplayName =
        "When the target show already has the report's YouTube video as another report, the whole request is a conflict and nothing is written, because the show would have two reports for one video.")]
    public async Task duplicate_video_in_target_show_is_conflict()
    {
        // Arrange
        var organisation = CreateOrganisation();
        var show = SeedShow(organisation);
        var existing = SeedReport(organisation, report => report.SetNewsShowProperties(show));
        var incoming = SeedReport(organisation, report => report.YouTubeId = existing.YouTubeId);

        // Act
        var result = await Move(show.Id, [incoming.Id]);

        // Assert
        result.Status.Should().Be(NewsReportNewsShowMoveStatus.Conflict);
        result.ConflictReportIds.Should().ContainSingle().Which.Should().Be(incoming.Id);
        _savedReports.Should().BeEmpty();
        _organisationMovedIds.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "An unknown report id is not found and nothing is written, and a TvShowEpisode id or a film id is a conflict, because one id cannot be both.")]
    public async Task not_found_and_other_playable_ids_refuse()
    {
        // Arrange
        var organisation = CreateOrganisation();
        var show = SeedShow(organisation);
        var report = SeedReport(organisation);
        var filmId = _fixture.CreateGuid();
        _films.Add(new Film(_fixture.CreateTitle()) { Id = filmId });

        // Act
        var missing = await Move(show.Id, [_fixture.CreateGuid(), report.Id]);
        var asFilm = await Move(show.Id, [filmId]);

        // Assert
        missing.Status.Should().Be(NewsReportNewsShowMoveStatus.NotFound);
        missing.NotFoundReportIds.Should().ContainSingle();
        asFilm.Status.Should().Be(NewsReportNewsShowMoveStatus.Conflict);
        asFilm.ConflictReportIds.Should().ContainSingle().Which.Should().Be(filmId);
        _savedReports.Should().BeEmpty();
        _organisationMovedIds.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "Clearing the show (move to desk) removes newsShowId and newsShowName in each report's own organisation, and a report with no show is reported as already moved.")]
    public async Task clear_show_patches_each_own_organisation()
    {
        // Arrange
        var firstOrg = CreateOrganisation();
        var firstShow = SeedShow(firstOrg);
        var withShow = SeedReport(firstOrg, report => report.SetNewsShowProperties(firstShow));
        var secondOrg = CreateOrganisation();
        var secondShow = SeedShow(secondOrg);
        var otherOrgReport = SeedReport(secondOrg, report => report.SetNewsShowProperties(secondShow));
        var noShow = SeedReport(firstOrg);

        // Act
        var result = await Move(null, [withShow.Id, otherOrgReport.Id, noShow.Id]);

        // Assert
        result.Status.Should().Be(NewsReportNewsShowMoveStatus.Accepted);
        result.MovedReportIds.Should().BeEquivalentTo([withShow.Id, otherOrgReport.Id]);
        result.AlreadyMovedReportIds.Should().ContainSingle().Which.Should().Be(noShow.Id);
        _savedReports.Should().HaveCount(2);
        _savedReports.Should().OnlyContain(report =>
            report.NewsShowId == null && report.NewsShowName == null);
    }

    [Fact(DisplayName =
        "When the show or its organisation is being indexed, the move is a conflict marked retryable and nothing is written.")]
    public async Task busy_lock_is_retryable_conflict()
    {
        // Arrange
        var organisation = CreateOrganisation();
        var show = SeedShow(organisation);
        var report = SeedReport(organisation);
        var held = await _locks.TryAcquire(show.Id, DomainTestFixture.UtcToday, TimeSpan.FromMinutes(5),
            NewsReportNewsShowMoveService.LockSource);
        held.Should().NotBeNull();

        // Act
        var result = await Move(show.Id, [report.Id]);

        // Assert
        result.Status.Should().Be(NewsReportNewsShowMoveStatus.Conflict);
        result.Retryable.Should().BeTrue();
        _savedReports.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "An empty id list, an empty id, or more than the limit is a bad request and nothing is read or written.")]
    public async Task invalid_requests_are_bad_request()
    {
        // Arrange
        var organisation = CreateOrganisation();
        var show = SeedShow(organisation);

        // Act
        var empty = await Move(show.Id, []);
        var blank = await Move(show.Id, [Guid.Empty]);
        var tooMany = await Move(show.Id, Enumerable.Range(1, NewsReportNewsShowMoveLimits.MaxReportsPerRequest + 1)
            .Select(_ => _fixture.CreateGuid()));

        // Assert
        empty.Status.Should().Be(NewsReportNewsShowMoveStatus.BadRequest);
        blank.Status.Should().Be(NewsReportNewsShowMoveStatus.BadRequest);
        tooMany.Status.Should().Be(NewsReportNewsShowMoveStatus.BadRequest);
        _savedReports.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "An unknown news show is not found and a removed news show cannot take reports, both with nothing written.")]
    public async Task unknown_and_removed_show_refuse()
    {
        // Arrange
        var organisation = CreateOrganisation();
        var report = SeedReport(organisation);
        var removed = SeedShow(organisation, show => show.Removed = true);

        // Act
        var unknown = await Move(_fixture.CreateGuid(), [report.Id]);
        var removedResult = await Move(removed.Id, [report.Id]);

        // Assert
        unknown.Status.Should().Be(NewsReportNewsShowMoveStatus.NotFound);
        removedResult.Status.Should().Be(NewsReportNewsShowMoveStatus.BadRequest);
        _savedReports.Should().BeEmpty();
    }

    [Theory(DisplayName =
        "When either the target show lease or the target organisation lease is held, a cross-organisation move returns " +
        "a retryable Conflict before invoking INewsReportOrganisationMoveService (#1644).")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task busy_lock_refuses_cross_org_move_before_organisation_move(bool lockOrganisation)
    {
        // Arrange
        var target = CreateOrganisation();
        var show = SeedShow(target);
        var source = CreateOrganisation();
        var report = SeedReport(source);
        await _locks.TryAcquire(
            lockOrganisation ? target.Id : show.Id,
            DomainTestFixture.UtcToday,
            TimeSpan.FromMinutes(5),
            NewsReportNewsShowMoveService.LockSource);

        // Act
        var result = await Move(show.Id, [report.Id]);

        // Assert
        result.Status.Should().Be(NewsReportNewsShowMoveStatus.Conflict);
        result.Retryable.Should().BeTrue();
        _mocker.GetMock<INewsReportOrganisationMoveService>().Verify(
            s => s.MoveAsync(It.IsAny<NewsReportOrganisationMoveCommand>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact(DisplayName =
        "When the first cross-organisation group fails with a retryable Conflict (source org busy), MoveAsync returns " +
        "a retryable Conflict instead of Failed (#1644).")]
    public async Task cross_org_transient_conflict_surfaces_retryable_conflict()
    {
        // Arrange
        var target = CreateOrganisation();
        var show = SeedShow(target);
        var source = CreateOrganisation();
        var report = SeedReport(source);
        _mocker.GetMock<INewsReportOrganisationMoveService>()
            .Setup(s => s.MoveAsync(It.IsAny<NewsReportOrganisationMoveCommand>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new NewsReportOrganisationMoveResult(
                NewsReportOrganisationMoveStatus.Conflict,
                source.Id,
                target.Id,
                Error: "busy")
            {
                Retryable = true
            });

        // Act
        var result = await Move(show.Id, [report.Id]);

        // Assert
        result.Status.Should().Be(NewsReportNewsShowMoveStatus.Conflict);
        result.Retryable.Should().BeTrue();
        _savedReports.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "When two reports in the same move request share a YouTubeId, the batch is refused as Conflict naming both " +
        "reports and nothing is saved (#1644).")]
    public async Task same_batch_duplicate_youtube_ids_are_conflict()
    {
        // Arrange
        var organisation = CreateOrganisation();
        var show = SeedShow(organisation);
        var sharedVideoId = _fixture.CreateYouTubeId();
        var first = SeedReport(organisation, r => r.YouTubeId = sharedVideoId);
        var second = SeedReport(organisation, r => r.YouTubeId = sharedVideoId);

        // Act
        var result = await Move(show.Id, [first.Id, second.Id]);

        // Assert
        result.Status.Should().Be(NewsReportNewsShowMoveStatus.Conflict);
        result.ConflictReportIds.Should().BeEquivalentTo([first.Id, second.Id]);
        _savedReports.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "Clearing a report from a removed NewsShow onto an active NewsOrganisation restores the organisation's " +
        "ParentRemoved=false, PublisherSearchTerms, PublisherLanguage, and ParentMetadataVersion, clears show fields, " +
        "and pushes the report back to search (#1644).")]
    public async Task clear_show_from_removed_show_restores_org_projection_and_uploads_to_search()
    {
        // Arrange
        var org = CreateOrganisation(o =>
        {
            o.Removed = false;
            o.SearchTerms = "org terms";
            o.Language = "en";
            o.Timestamp = 7;
        });
        var removedShow = SeedShow(org, s =>
        {
            s.Removed = true;
            s.SearchTerms = "removed show terms";
            s.Language = "es";
            s.Timestamp = 12;
        });
        var report = SeedReport(org, r => r.SetNewsShowProperties(removedShow, org.Removed));
        report.ParentRemoved.Should().BeTrue();

        // Act
        var result = await Move(null, [report.Id]);

        // Assert
        result.Status.Should().Be(NewsReportNewsShowMoveStatus.Accepted);
        report.NewsShowId.Should().BeNull();
        report.NewsShowName.Should().BeNull();
        report.ParentRemoved.Should().BeFalse();
        report.PublisherSearchTerms.Should().Be("org terms");
        report.PublisherLanguage.Should().Be("en");
        report.ParentMetadataVersion.Should().Be(7);
        _uploaded.Should().ContainSingle().Which.Id.Should().Be(report.Id.ToString());
    }

    [Fact(DisplayName =
        "Clearing a report whose current NewsShow indexing lease is held refuses as a retryable Conflict and writes nothing (#1644).")]
    public async Task clear_show_while_show_lease_held_is_retryable_conflict()
    {
        // Arrange
        var org = CreateOrganisation();
        var show = SeedShow(org);
        var report = SeedReport(org, r => r.SetNewsShowProperties(show));
        await _locks.TryAcquire(
            show.Id,
            DomainTestFixture.UtcToday,
            TimeSpan.FromMinutes(5),
            NewsReportNewsShowMoveService.LockSource);

        // Act
        var result = await Move(null, [report.Id]);

        // Assert
        result.Status.Should().Be(NewsReportNewsShowMoveStatus.Conflict);
        result.Retryable.Should().BeTrue();
        _savedReports.Should().BeEmpty();
    }
}
