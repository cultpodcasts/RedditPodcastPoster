using Api.Dtos;
using Api.Models;
using Api.Services;
using Api.Services.Episodes;
using Api.Services.News;
using Api.Services.Podcasts;
using Api.Handlers;
using Api.Handlers.Podcasts;
using RedditPodcastPoster.Persistence.Abstractions;
using FluentAssertions;
using Moq;
using Moq.AutoMock;
using Microsoft.Extensions.Logging.Abstractions;
using RedditPodcastPoster.EntitySearchIndexer.D1Search;
using RedditPodcastPoster.Models.Films;
using RedditPodcastPoster.Models.TvShows;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.Models.Catalogue;
using RedditPodcastPoster.Models.ContentKinds;
using RedditPodcastPoster.Models.News;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using Xunit;

using EpisodeFilmMoveRequest = Api.Models.EpisodeFilmMoveRequest;
using EpisodeYouTubeAlternateAttachRequest = Api.Models.EpisodeYouTubeAlternateAttachRequest;

namespace FunctionHost.Tests.BusinessRules.MovePreviews;

/// <summary>#2167: a trial run of a move, attach, transfer or edit reports what the write would do and saves nothing.</summary>
public class MovePreviewRules
{
    private readonly DomainTestFixture _fixture = new();
    private readonly AutoMocker _mocker = new();

    private void VerifyOnlyReads<T>() where T : class =>
        _mocker.GetMock<T>().Invocations.Should().OnlyContain(x =>
            x.Method.Name.StartsWith("Get") || x.Method.Name.StartsWith("Find"));

    private (NewsShow Show, NewsReport Report) ArrangeShowAndReport()
    {
        var organisationId = _fixture.CreateGuid();
        var show = new NewsShow(_fixture.CreateTitle()) { NewsOrganisationId = organisationId };
        var report = new NewsReport { Id = _fixture.CreateGuid(), NewsOrganisationId = organisationId };
        _mocker.GetMock<INewsShowRepository>().Setup(x => x.GetNewsShow(show.Id)).ReturnsAsync(show);
        _mocker.GetMock<INewsOrganisationRepository>()
            .Setup(x => x.GetNewsOrganisation(organisationId))
            .ReturnsAsync(new NewsOrganisation(_fixture.CreateTitle()) { Id = organisationId });
        _mocker.GetMock<INewsReportRepository>()
            .Setup(x => x.GetAllBy(It.IsAny<System.Linq.Expressions.Expression<Func<NewsReport, bool>>>()))
            .Returns(new[] { report }.ToAsyncEnumerable());
        _mocker.GetMock<ITvShowEpisodeRepository>()
            .Setup(x => x.GetAllBy(It.IsAny<System.Linq.Expressions.Expression<Func<TvShowEpisode, bool>>>()))
            .Returns(AsyncEnumerable.Empty<TvShowEpisode>());
        _mocker.GetMock<IFilmRepository>()
            .Setup(x => x.GetAllBy(It.IsAny<System.Linq.Expressions.Expression<Func<Film, bool>>>()))
            .Returns(AsyncEnumerable.Empty<Film>());
        return (show, report);
    }

    [Fact(DisplayName = "Previewing a news report move to a show lists the reports it would move and writes nothing.")]
    public async Task news_report_move_preview_writes_nothing()
    {
        // Arrange
        var (show, report) = ArrangeShowAndReport();
        var sut = _mocker.CreateInstance<NewsReportNewsShowMoveService>();

        // Act
        var preview = await sut.PreviewAsync(
            new NewsReportNewsShowMoveCommand(show.Id, [report.Id]), CancellationToken.None);

        // Assert
        preview!.WouldBeAccepted.Should().BeTrue();
        preview.ReportIdsToMove.Should().Equal(report.Id);
        VerifyOnlyReads<INewsReportRepository>();
        _mocker.GetMock<IParentIndexingLockStore>().Invocations.Should().BeEmpty();
    }

    [Fact(DisplayName = "A news report move to a removed show is refused by its preview, as the move refuses it.")]
    public async Task news_report_move_preview_refuses_a_removed_show()
    {
        // Arrange
        var (show, report) = ArrangeShowAndReport();
        show.Removed = true;
        var sut = _mocker.CreateInstance<NewsReportNewsShowMoveService>();

        // Act
        var preview = await sut.PreviewAsync(
            new NewsReportNewsShowMoveCommand(show.Id, [report.Id]), CancellationToken.None);

        // Assert
        preview!.WouldBeAccepted.Should().BeFalse();
        preview.Error.Should().Be("A removed news show cannot take reports");
    }

    [Fact(DisplayName = "A preview refuses a report whose organisation no longer exists, as the move would move nothing.")]
    public async Task news_report_move_preview_refuses_a_report_of_a_missing_organisation()
    {
        // Arrange
        var (show, report) = ArrangeShowAndReport();
        report.NewsOrganisationId = _fixture.CreateGuid();
        var organisationMove = _mocker.CreateInstance<NewsReportOrganisationMoveService>();
        _mocker.Use<INewsReportOrganisationMoveService>(organisationMove);
        var sut = _mocker.CreateInstance<NewsReportNewsShowMoveService>();

        // Act
        var preview = await sut.PreviewAsync(
            new NewsReportNewsShowMoveCommand(show.Id, [report.Id]), CancellationToken.None);

        // Assert
        preview!.WouldBeAccepted.Should().BeFalse();
        preview.NotFoundReportIds.Should().Equal(report.Id);
    }

    [Fact(DisplayName = "Previewing a kind transfer says one is already running while its job waits in the queue.")]
    public async Task kind_transfer_preview_refuses_while_a_job_is_queued()
    {
        // Arrange
        var podcastId = _fixture.CreateGuid();
        _mocker.GetMock<TimeProvider>().Setup(x => x.GetUtcNow()).Returns(DateTimeOffset.UtcNow);
        _mocker.GetMock<IParentKindTransferJobStore>()
            .Setup(x => x.Get(podcastId))
            .ReturnsAsync(new ParentKindTransferJob
            {
                PodcastId = podcastId,
                TargetKind = CatalogueParentKind.TvShow,
                Phase = ParentKindTransferJobPhase.Queued,
                EnqueuedUtc = DateTime.UtcNow
            });
        var sut = _mocker.CreateInstance<PodcastKindTransferService>();

        // Act
        var preview = await sut.PreviewAsync(podcastId, CatalogueParentKind.TvShow, CancellationToken.None);

        // Assert
        preview!.WouldBeAccepted.Should().BeFalse();
        preview.Error.Should().Be("A transfer of this podcast is already running");
    }

    [Fact(DisplayName = "A kind transfer preview to a news show is a bad request, as the transfer refuses that target.")]
    public async Task kind_transfer_preview_to_a_news_show_is_refused()
    {
        // Arrange
        var service = _mocker.GetMock<IPodcastKindTransferService>();
        var context = _mocker.GetMock<IHandlerContext>();
        var sut = _mocker.CreateInstance<PostPodcastKindTransferPreviewHandler>();

        // Act
        await sut.Handle(context.Object,
            new PodcastKindTransferCommand(_fixture.CreateGuid(),
                new global::Api.Models.PodcastKindTransferRequest { TargetKind = CatalogueParentKind.NewsShow }),
            CancellationToken.None);

        // Assert
        context.Verify(x => x.BadRequest(It.IsAny<object>(), It.IsAny<CancellationToken>()), Times.Once);
        service.Invocations.Should().BeEmpty();
    }

    [Fact(DisplayName = "Previewing a news show edit lists the fields it would change and saves nothing.")]
    public async Task news_show_patch_preview_saves_nothing()
    {
        // Arrange
        var (show, _) = ArrangeShowAndReport();
        var description = _fixture.CreateTitle();
        _mocker.Use(new EpisodeSearchIndexCleanup(
            null!,
            _mocker.GetMock<ID1SearchSyncClient>().Object,
            NullLogger<EpisodeSearchIndexCleanup>.Instance));
        var sut = _mocker.CreateInstance<NewsShowService>();

        // Act
        var preview = await sut.PreviewUpdateAsync(
            new NewsShowChangeRequestWrapper(show.Id, new global::Api.Models.NewsShowChangeRequest { Description = description }),
            CancellationToken.None);

        // Assert
        preview!.WouldBeAccepted.Should().BeTrue();
        preview.Changes.Should().ContainSingle(x => x.After!.Contains(description));
        VerifyOnlyReads<INewsShowRepository>();
    }

    [Fact(DisplayName = "Previewing a kind transfer of an unknown podcast says it would be refused and writes nothing.")]
    public async Task kind_transfer_preview_of_unknown_podcast()
    {
        // Arrange
        var sut = _mocker.CreateInstance<PodcastKindTransferService>();

        // Act
        var preview = await sut.PreviewAsync(
            _fixture.CreateGuid(), CatalogueParentKind.TvShow, CancellationToken.None);

        // Assert
        preview!.WouldBeAccepted.Should().BeFalse();
        preview.Error.Should().Be("Podcast not found");
        _mocker.GetMock<IParentKindTransferLockStore>().Invocations.Should()
            .OnlyContain(x => x.Method.Name == nameof(IParentKindTransferLockStore.TryGet));
    }

    [Fact(DisplayName = "Previewing a kind transfer reports the episodes it would move and writes nothing.")]
    public async Task kind_transfer_preview_counts_episodes()
    {
        // Arrange
        var podcast = _fixture.CreatePodcast(x =>
        {
            x.YouTubeChannelId = string.Empty;
            x.YouTubePlaylistId = string.Empty;
        });
        var episode = new RedditPodcastPoster.Models.Episodes.Episode { Id = _fixture.CreateGuid() };
        _mocker.GetMock<IPodcastRepository>().Setup(x => x.GetPodcast(podcast.Id)).ReturnsAsync(podcast);
        _mocker.GetMock<IEpisodeRepository>()
            .Setup(x => x.GetByPodcastId(podcast.Id))
            .Returns(new[] { episode }.ToAsyncEnumerable());
        var sut = _mocker.CreateInstance<PodcastKindTransferService>();

        // Act
        var preview = await sut.PreviewAsync(podcast.Id, CatalogueParentKind.TvShow, CancellationToken.None);

        // Assert
        preview!.EpisodeCount.Should().Be(1);
        VerifyOnlyReads<IPodcastRepository>();
        VerifyOnlyReads<IEpisodeRepository>();
        VerifyOnlyReads<ITvShowRepository>();
    }

    [Fact(DisplayName = "An episode preview for a move to film or a YouTube alternate refuses a removed episode.")]
    public async Task episode_previews_refuse_a_removed_episode()
    {
        // Arrange
        var podcast = _fixture.CreatePodcast();
        var episode = new RedditPodcastPoster.Models.Episodes.Episode { Id = _fixture.CreateGuid(), Removed = true };
        _mocker.GetMock<IPodcastRepository>().Setup(x => x.GetPodcast(podcast.Id)).ReturnsAsync(podcast);
        _mocker.GetMock<IEpisodeRepository>()
            .Setup(x => x.GetEpisode(podcast.Id, episode.Id))
            .ReturnsAsync(episode);
        var film = _mocker.CreateInstance<EpisodeFilmMoveService>();
        var alternate = _mocker.CreateInstance<YouTubeAlternateAttachService>();

        // Act
        var moved = await film.PreviewAsync(
            new EpisodeFilmMoveCommand(podcast.Id, episode.Id, new EpisodeFilmMoveRequest()), CancellationToken.None);
        var attached = await alternate.PreviewAsync(
            new EpisodeYouTubeAlternateAttachCommand(podcast.Id, episode.Id,
                new EpisodeYouTubeAlternateAttachRequest(ContentKind.NewsReport, _fixture.CreateGuid())),
            CancellationToken.None);

        // Assert
        moved!.WouldBeAccepted.Should().BeFalse();
        attached!.WouldBeAccepted.Should().BeFalse();
        VerifyOnlyReads<IEpisodeRepository>();
        VerifyOnlyReads<IFilmRepository>();
    }

    [Fact(DisplayName = "A preview of moving an unknown news report to a film is refused and writes nothing.")]
    public async Task news_report_film_preview_of_unknown_report()
    {
        // Arrange
        var sut = _mocker.CreateInstance<NewsReportFilmMoveService>();

        // Act
        var preview = await sut.PreviewAsync(
            new NewsReportFilmMoveCommand(_fixture.CreateGuid(), new EpisodeFilmMoveRequest()), CancellationToken.None);

        // Assert
        preview!.WouldBeAccepted.Should().BeFalse();
        VerifyOnlyReads<INewsReportRepository>();
        VerifyOnlyReads<IFilmRepository>();
    }
}
