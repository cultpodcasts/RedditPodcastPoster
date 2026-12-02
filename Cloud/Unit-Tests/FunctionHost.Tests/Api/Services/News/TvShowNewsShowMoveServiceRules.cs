using FluentAssertions;
using Microsoft.Extensions.Logging;
using Moq;
using Moq.AutoMock;
using Api.Models;
using Api.Services.News;
using RedditPodcastPoster.Cloudflare.Models;
using RedditPodcastPoster.EntitySearchIndexer.Extensions;
using RedditPodcastPoster.EntitySearchIndexer.Services;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.Models.Catalogue;
using RedditPodcastPoster.Models.Episodes;
using RedditPodcastPoster.Models.Films;
using RedditPodcastPoster.Models.News;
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
    private bool _searchUploadSucceeds = true;
    private readonly List<Guid> _shortLinkDeletes = [];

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
                    NewsOrganisationName = organisation.Name
                };
                _newsShows.Add(show);
                return new NewsShowCreateResult(
                    NewsShowCreateStatus.Accepted,
                    Id: show.Id,
                    Name: show.Name,
                    NewsOrganisationId: show.NewsOrganisationId,
                    NewsOrganisationName: organisation.Name);
            });

        _mocker.GetMock<IPlayableSearchDocumentSwap>()
            .Setup(s => s.UploadAsync(It.IsAny<IReadOnlyList<EpisodeSearchRecord>>(), It.IsAny<CancellationToken>()))
            .Callback<IReadOnlyList<EpisodeSearchRecord>, CancellationToken>((documents, _) => _uploads.Add(documents))
            .ReturnsAsync(() => _searchUploadSucceeds);

        _mocker.GetMock<IShortnerService>()
            .Setup(s => s.Delete(It.IsAny<PodcastEpisode>()))
            .Callback<PodcastEpisode>(target => _shortLinkDeletes.Add(target.Episode.Id))
            .ReturnsAsync(() => new DeleteResult(true));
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
        "The news show keeps the TV show's discovery indexing and latestReleased, so the hourly indexer keeps finding new playables.")]
    public async Task news_show_keeps_tv_indexing_and_latest_released()
    {
        // Arrange
        var show = SeedShow();
        show.Indexing = new RedditPodcastPoster.Models.Catalogue.CatalogueIndexingSource
        {
            IndexAllEpisodes = true
        };
        show.LatestReleased = DateTime.UtcNow.AddDays(-2);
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
}
