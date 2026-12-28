using System.Linq.Expressions;
using FluentAssertions;
using Moq;
using Moq.AutoMock;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.Models.News;
using RedditPodcastPoster.Models.Services;
using RedditPodcastPoster.Models.TvShows;
using RedditPodcastPoster.Models.YouTube;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using RemovedContentReport;
using RemovedContentReport.Detection;
using Xunit;

namespace RemovedContentReport.Tests.BusinessRules;

/// <summary>#1935 slice B, first piece: the report takes any series kind by type and name or id.</summary>
public class RemovedContentReportSeriesSelectorRules
{
    private readonly DomainTestFixture _fixture = new();
    private readonly AutoMocker _mocker = new();
    private readonly TvShow _show;
    private readonly NewsOrganisation _organisation;
    private readonly NewsShow _newsShow;

    public RemovedContentReportSeriesSelectorRules()
    {
        _show = new TvShow(_fixture.CreateTitle());
        _organisation = new NewsOrganisation(_fixture.CreateTitle());
        _newsShow = new NewsShow(_fixture.CreateTitle()) { NewsOrganisationId = _organisation.Id };
        _mocker.GetMock<ITvShowRepository>().Setup(r => r.GetTvShow(_show.Id)).ReturnsAsync(_show);
        _mocker.GetMock<INewsOrganisationRepository>()
            .Setup(r => r.GetNewsOrganisation(_organisation.Id)).ReturnsAsync(_organisation);
        _mocker.GetMock<INewsShowRepository>().Setup(r => r.GetNewsShow(_newsShow.Id)).ReturnsAsync(_newsShow);
        _mocker.GetMock<IYouTubeVideoStatusReader>()
            .Setup(r => r.ReadAsync(It.IsAny<IEnumerable<string>>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((IEnumerable<string> ids, int _, CancellationToken _) => new YouTubeStatusReadResult(
                ids.Distinct().ToDictionary(id => id, id => new YouTubeUploadSignal(id, YouTubeUploadState.NotReturned)),
                Calls: 1, QuotaUnits: 1, QuotaExhausted: false, BudgetReached: false));
    }

    private Dictionary<string, ServiceLink> YouTubeLink()
    {
        var id = _fixture.CreateYouTubeId();
        return new Dictionary<string, ServiceLink>
        {
            ["youtube"] = new() { Url = _fixture.DefaultYouTubeUrl(id) }
        };
    }

    private TvShowEpisode TvEpisode(bool removed = false) =>
        new(_fixture.CreateTitle()) { TvShowId = _show.Id, Services = YouTubeLink(), Removed = removed };

    private NewsReport Report(bool removed = false, Guid? newsShowId = null) =>
        new(_fixture.CreateTitle())
        {
            NewsOrganisationId = _organisation.Id, NewsShowId = newsShowId, Services = YouTubeLink(), Removed = removed
        };

    private void GivenTvEpisodes(params TvShowEpisode[] episodes) =>
        _mocker.GetMock<ITvShowEpisodeRepository>()
            .Setup(r => r.GetByTvShowId(_show.Id))
            .Returns(episodes.ToAsyncEnumerable());

    private void GivenReports(params NewsReport[] reports)
    {
        var repository = _mocker.GetMock<INewsReportRepository>();
        repository.Setup(r => r.GetByNewsOrganisationId(_organisation.Id)).Returns(reports.ToAsyncEnumerable());
        repository
            .Setup(r => r.GetByNewsOrganisationId(_organisation.Id, It.IsAny<Expression<Func<NewsReport, bool>>>()))
            .Returns((Guid _, Expression<Func<NewsReport, bool>> selector) =>
                reports.Where(selector.Compile()).ToAsyncEnumerable());
    }

    private async Task<(int Exit, string Report)> Run(RemovedContentReportRequest request)
    {
        var sut = _mocker.CreateInstance<RemovedContentReportProcessor>();
        var output = new StringWriter();
        var exit = await sut.Run(request, output);
        return (exit, output.ToString());
    }

    [Theory(DisplayName =
        "A TV show is reported by id under either spelling of its type, listing its episodes that are not already " +
        "removed, because a publisher purges series of every kind.")]
    [InlineData("tv-show")]
    [InlineData("TvShow")]
    public async Task tv_show_episodes_are_reported(string type)
    {
        // Arrange
        var live = TvEpisode();
        var removed = TvEpisode(removed: true);
        GivenTvEpisodes(live, removed);

        // Act
        var (exit, report) = await Run(new RemovedContentReportRequest { Type = type, Id = _show.Id });

        // Assert
        exit.Should().Be(RemovedContentReportProcessor.ExitOk);
        report.Should().Contain(_show.Name).And.Contain(live.Title).And.Contain("[LikelyRemoved");
        report.Should().NotContain(removed.Title);
    }

    [Fact(DisplayName =
        "A news organisation report covers all of its reports, its shows' reports included.")]
    public async Task news_organisation_covers_all_its_reports()
    {
        // Arrange
        var desk = Report();
        var shown = Report(newsShowId: _newsShow.Id);
        GivenReports(desk, shown);

        // Act
        var (exit, report) = await Run(
            new RemovedContentReportRequest { Type = "news-organisation", Id = _organisation.Id });

        // Assert
        exit.Should().Be(RemovedContentReportProcessor.ExitOk);
        report.Should().Contain(desk.Title).And.Contain(shown.Title);
    }

    [Fact(DisplayName = "A news show report covers only that show's reports, not its organisation's other reports.")]
    public async Task news_show_covers_only_its_own_reports()
    {
        // Arrange
        var desk = Report();
        var shown = Report(newsShowId: _newsShow.Id);
        var removed = Report(removed: true, newsShowId: _newsShow.Id);
        GivenReports(desk, shown, removed);

        // Act
        var (_, report) = await Run(new RemovedContentReportRequest { Type = "news-show", Id = _newsShow.Id });

        // Assert
        report.Should().Contain(shown.Title);
        report.Should().NotContain(desk.Title).And.NotContain(removed.Title);
    }

    [Fact(DisplayName =
        "A catalogue item with a gone YouTube video and a Spotify link is partially unavailable, because catalogue " +
        "items hold links rather than ids and Spotify is not checked.")]
    public async Task catalogue_item_with_another_link_is_not_likely_removed()
    {
        // Arrange
        var episode = TvEpisode();
        episode.Services!["spotify"] = new ServiceLink { Url = _fixture.Create<Uri>() };
        GivenTvEpisodes(episode);

        // Act
        var (_, report) = await Run(new RemovedContentReportRequest { Type = "tv-show", Id = _show.Id });

        // Assert
        report.Should().Contain("[PartiallyUnavailable").And.NotContain("[LikelyRemoved");
    }

    [Fact(DisplayName =
        "A YouTube link with no readable video id counts as held even when an additional upload is gone, because " +
        "the unreadable link was never checked.")]
    public async Task unreadable_youtube_link_beside_a_gone_upload_is_not_likely_removed()
    {
        // Arrange
        var episode = TvEpisode();
        episode.Services!["youtube"] = new ServiceLink { Url = _fixture.Create<Uri>() };
        episode.AdditionalYouTube = [new YouTubeAlternate { YouTubeId = _fixture.CreateYouTubeId(), Url = _fixture.Create<Uri>() }];
        GivenTvEpisodes(episode);

        // Act
        var (_, report) = await Run(new RemovedContentReportRequest { Type = "tv-show", Id = _show.Id });

        // Assert
        report.Should().Contain("[PartiallyUnavailable").And.NotContain("[LikelyRemoved");
    }

    [Fact(DisplayName =
        "A name matching two series of the type exits 2 and lists both ids, because only an exact id removes the doubt.")]
    public async Task ambiguous_name_lists_candidates()
    {
        // Arrange
        var other = new TvShow(_show.Name);
        _mocker.GetMock<ITvShowRepository>()
            .Setup(r => r.GetAllBy(It.IsAny<Expression<Func<TvShow, bool>>>()))
            .Returns(new[] { _show, other }.ToAsyncEnumerable());

        // Act
        var (exit, report) = await Run(new RemovedContentReportRequest { Type = "tv-show", Name = _show.Name });

        // Assert
        exit.Should().Be(RemovedContentReportProcessor.ExitPodcastNotResolved);
        report.Should().Contain(_show.Id.ToString()).And.Contain(other.Id.ToString());
    }

    [Theory(DisplayName =
        "An unknown series type, film included, or a podcast selector with another type exits 2 and reads nothing, " +
        "because the report must not guess which series was meant.")]
    [InlineData("film", false)]
    [InlineData("series", false)]
    [InlineData("tv-show", true)]
    public async Task unusable_selector_reads_nothing(string type, bool usePodcastAlias)
    {
        // Arrange
        var request = new RemovedContentReportRequest
        {
            Type = type,
            Id = usePodcastAlias ? null : _show.Id,
            PodcastId = usePodcastAlias ? _fixture.CreateGuid() : null
        };

        // Act
        var (exit, _) = await Run(request);

        // Assert
        exit.Should().Be(RemovedContentReportProcessor.ExitPodcastNotResolved);
        _mocker.GetMock<ITvShowRepository>().Invocations.Should().BeEmpty();
        _mocker.GetMock<ITvShowEpisodeRepository>().Invocations.Should().BeEmpty();
    }

    [Fact(DisplayName = "A series report only reads: every catalogue repository call is a Get, because it is report only.")]
    public async Task series_report_only_reads()
    {
        // Arrange
        GivenReports(Report(newsShowId: _newsShow.Id));

        // Act
        await Run(new RemovedContentReportRequest { Type = "news-show", Id = _newsShow.Id });

        // Assert
        var calls = _mocker.GetMock<INewsShowRepository>().Invocations
            .Concat(_mocker.GetMock<INewsReportRepository>().Invocations)
            .Select(i => i.Method.Name)
            .ToArray();
        calls.Should().NotBeEmpty().And.OnlyContain(name => name.StartsWith("Get"));
    }
}
