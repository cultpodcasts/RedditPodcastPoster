using FluentAssertions;
using Moq;
using Moq.AutoMock;
using RedditPodcastPoster.Models.Catalogue;
using RedditPodcastPoster.Models.ContentKinds;
using RedditPodcastPoster.Models.Episodes;
using RedditPodcastPoster.Models.News;
using RedditPodcastPoster.Models.Podcasts;
using RedditPodcastPoster.Models.StagedSubmissions;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using RedditPodcastPoster.UrlSubmission.Models;
using RedditPodcastPoster.UrlSubmission.Staging;
using Xunit;

namespace RedditPodcastPoster.UrlSubmission.Tests.BusinessRules.UrlSubmission;

/// <summary>The post-commit index and hero steps for a committed staged item (#1684 step 4, #1700 review).</summary>
public class StagedSubmissionPostCommitRules
{
    private readonly AutoMocker _mocker = new();

    public StagedSubmissionPostCommitRules()
    {
        _mocker.Use<TimeProvider>(TimeProvider.System);
    }

    private StagedSubmissionPostCommit Sut() => _mocker.CreateInstance<StagedSubmissionPostCommit>();

    private Mock<IStagedSubmissionSearchUploader> Uploader() => _mocker.GetMock<IStagedSubmissionSearchUploader>();

    private void SetUpPodcastEpisode(Guid podcastId, Guid episodeId)
    {
        _mocker.GetMock<IPodcastRepository>()
            .Setup(x => x.GetPodcast(podcastId))
            .ReturnsAsync(new Podcast { Id = podcastId, Name = "podcast" });
        _mocker.GetMock<IEpisodeRepository>()
            .Setup(x => x.GetEpisode(podcastId, episodeId))
            .ReturnsAsync(new Episode { Id = episodeId, PodcastId = podcastId, Title = "episode" });
    }

    private (Guid organisationId, NewsShow show, NewsReport report) SetUpNewsShowReport(Guid reportId)
    {
        var organisationId = Guid.NewGuid();
        var showId = Guid.NewGuid();
        var show = new NewsShow("show")
        {
            Id = showId,
            NewsOrganisationId = organisationId,
            NewsOrganisationName = "Outlet"
        };
        var report = new NewsReport("report")
        {
            Id = reportId,
            NewsOrganisationId = organisationId,
            NewsShowId = showId
        };
        _mocker.GetMock<INewsShowRepository>().Setup(x => x.GetNewsShow(showId)).ReturnsAsync(show);
        _mocker.GetMock<INewsReportRepository>()
            .Setup(x => x.GetNewsReport(organisationId, reportId))
            .ReturnsAsync(report);
        return (organisationId, show, report);
    }

    [Fact(DisplayName =
        "a committed podcast episode is uploaded to search by its episode id, then hero-checked on its podcast, and the result says it was indexed")]
    public async Task PodcastEpisodeIsIndexedByIdAndHeroChecked()
    {
        // Arrange
        var podcastId = Guid.NewGuid();
        var episodeId = Guid.NewGuid();
        SetUpPodcastEpisode(podcastId, episodeId);
        Uploader().Setup(x => x.UploadPodcastEpisodeAsync(episodeId, It.IsAny<CancellationToken>())).ReturnsAsync(true);

        // Act
        var result = await Sut().RunAsync(
            new StagedCommittedItem(ContentKind.Episode, StagedSubmissionParentKind.Podcast, podcastId, episodeId));

        // Assert
        result.Should().Be(new StagedPostCommitResult(Indexed: true, HeroChecked: true));
        Uploader().Verify(x => x.UploadPodcastEpisodeAsync(episodeId, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact(DisplayName =
        "a committed podcast episode whose search upload reports failure is not indexed, but the hero check still runs, and the commit is not affected")]
    public async Task PodcastEpisodeUploadFailureIsBestEffort()
    {
        // Arrange
        var podcastId = Guid.NewGuid();
        var episodeId = Guid.NewGuid();
        SetUpPodcastEpisode(podcastId, episodeId);
        Uploader().Setup(x => x.UploadPodcastEpisodeAsync(episodeId, It.IsAny<CancellationToken>())).ReturnsAsync(false);

        // Act
        var result = await Sut().RunAsync(
            new StagedCommittedItem(ContentKind.Episode, StagedSubmissionParentKind.Podcast, podcastId, episodeId));

        // Assert
        result.Should().Be(new StagedPostCommitResult(Indexed: false, HeroChecked: true));
    }

    [Fact(DisplayName =
        "a committed podcast episode whose search upload throws is caught, reported as not indexed, and the hero check still runs")]
    public async Task PodcastEpisodeUploadExceptionIsCaught()
    {
        // Arrange
        var podcastId = Guid.NewGuid();
        var episodeId = Guid.NewGuid();
        SetUpPodcastEpisode(podcastId, episodeId);
        Uploader()
            .Setup(x => x.UploadPodcastEpisodeAsync(episodeId, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("search unavailable"));

        // Act: a thrown upload would fail this call, so a returned result proves the exception was caught.
        var result = await Sut().RunAsync(
            new StagedCommittedItem(ContentKind.Episode, StagedSubmissionParentKind.Podcast, podcastId, episodeId));

        // Assert
        result.Should().Be(new StagedPostCommitResult(Indexed: false, HeroChecked: true));
    }

    [Fact(DisplayName =
        "a committed podcast episode missing from the catalogue is not uploaded and is not hero-checked")]
    public async Task MissingPodcastEpisodeIsNotUploaded()
    {
        // Arrange
        var podcastId = Guid.NewGuid();
        var episodeId = Guid.NewGuid();
        _mocker.GetMock<IPodcastRepository>()
            .Setup(x => x.GetPodcast(podcastId))
            .ReturnsAsync(new Podcast { Id = podcastId, Name = "podcast" });
        _mocker.GetMock<IEpisodeRepository>()
            .Setup(x => x.GetEpisode(podcastId, episodeId))
            .ReturnsAsync((Episode?)null);

        // Act
        var result = await Sut().RunAsync(
            new StagedCommittedItem(ContentKind.Episode, StagedSubmissionParentKind.Podcast, podcastId, episodeId));

        // Assert
        result.Should().Be(new StagedPostCommitResult(Indexed: false, HeroChecked: false));
        Uploader().Verify(
            x => x.UploadPodcastEpisodeAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact(DisplayName =
        "a committed news report under a news show is indexed from its show with the owning news organisation as its series name, and is hero-checked on the show")]
    public async Task NewsShowReportIsIndexedFromShow()
    {
        // Arrange
        var reportId = Guid.NewGuid();
        var (_, show, _) = SetUpNewsShowReport(reportId);
        CatalogueSearchSource? uploaded = null;
        Uploader()
            .Setup(x => x.UploadEpisodeAsync(It.IsAny<CatalogueSearchSource>(), It.IsAny<CancellationToken>()))
            .Callback<CatalogueSearchSource, CancellationToken>((source, _) => uploaded = source)
            .ReturnsAsync(true);

        // Act
        var result = await Sut().RunAsync(
            new StagedCommittedItem(ContentKind.NewsReport, StagedSubmissionParentKind.NewsShow, show.Id, reportId));

        // Assert
        result.Should().Be(new StagedPostCommitResult(Indexed: true, HeroChecked: true));
        uploaded.Should().NotBeNull();
        uploaded!.Kind.Should().Be(CatalogueParentKind.NewsShow);
        uploaded.SeriesName.Should().Be("Outlet");
        uploaded.Episode.Id.Should().Be(reportId);
    }

    [Fact(DisplayName =
        "a committed news report under a news show whose show is missing is not uploaded and is not hero-checked")]
    public async Task MissingNewsShowReportIsNotUploaded()
    {
        // Arrange
        var newsShowId = Guid.NewGuid();
        var reportId = Guid.NewGuid();
        _mocker.GetMock<INewsShowRepository>().Setup(x => x.GetNewsShow(newsShowId)).ReturnsAsync((NewsShow?)null);

        // Act
        var result = await Sut().RunAsync(
            new StagedCommittedItem(ContentKind.NewsReport, StagedSubmissionParentKind.NewsShow, newsShowId, reportId));

        // Assert
        result.Should().Be(new StagedPostCommitResult(Indexed: false, HeroChecked: false));
        Uploader().Verify(
            x => x.UploadEpisodeAsync(It.IsAny<CatalogueSearchSource>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact(DisplayName =
        "a news report that belongs to another news show is not indexed under this show and is not hero-checked")]
    public async Task NewsReportOfAnotherNewsShowIsNotIndexedOrHeroChecked()
    {
        // Arrange
        var reportId = Guid.NewGuid();
        var (organisationId, show, _) = SetUpNewsShowReport(reportId);
        _mocker.GetMock<INewsReportRepository>()
            .Setup(x => x.GetNewsReport(organisationId, reportId))
            .ReturnsAsync(new NewsReport("report")
            {
                Id = reportId,
                NewsOrganisationId = organisationId,
                NewsShowId = Guid.NewGuid()
            });

        // Act
        var result = await Sut().RunAsync(
            new StagedCommittedItem(ContentKind.NewsReport, StagedSubmissionParentKind.NewsShow, show.Id, reportId));

        // Assert
        result.Should().Be(new StagedPostCommitResult(Indexed: false, HeroChecked: false));
        Uploader().Verify(
            x => x.UploadEpisodeAsync(It.IsAny<CatalogueSearchSource>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact(DisplayName =
        "a committed news report under a news show whose search upload throws is caught, reported as not indexed, and the hero check still runs")]
    public async Task NewsShowReportUploadExceptionIsCaught()
    {
        // Arrange
        var reportId = Guid.NewGuid();
        var (_, show, _) = SetUpNewsShowReport(reportId);
        Uploader()
            .Setup(x => x.UploadEpisodeAsync(It.IsAny<CatalogueSearchSource>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("search unavailable"));

        // Act: a thrown upload would fail this call, so a returned result proves the exception was caught.
        var result = await Sut().RunAsync(
            new StagedCommittedItem(ContentKind.NewsReport, StagedSubmissionParentKind.NewsShow, show.Id, reportId));

        // Assert
        result.Should().Be(new StagedPostCommitResult(Indexed: false, HeroChecked: true));
    }
}
