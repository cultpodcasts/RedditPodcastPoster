using System.Linq.Expressions;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Moq;
using Moq.AutoMock;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.Models.Episodes;
using RedditPodcastPoster.Models.News;
using RedditPodcastPoster.Models.Podcasts;
using RedditPodcastPoster.Models.Services;
using RedditPodcastPoster.Models.TvShows;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using RemovedContentReport;
using RemovedContentReport.Detection;
using Xunit;

namespace RemovedContentReport.Tests.BusinessRules;

/// <summary>#1935 spot checks: a random sample across series, so a removal is found without anybody seeing it.</summary>
public class RemovedContentSpotCheckRules
{
    private readonly DomainTestFixture _fixture = new();
    private readonly AutoMocker _mocker = new();
    private readonly List<Podcast> _podcasts = [];
    private readonly Dictionary<Guid, List<Episode>> _episodes = [];
    private readonly List<TvShow> _shows = [];
    private readonly Dictionary<Guid, List<TvShowEpisode>> _tvEpisodes = [];
    private readonly List<NewsOrganisation> _organisations = [];
    private readonly Dictionary<Guid, List<NewsReport>> _reports = [];

    public RemovedContentSpotCheckRules()
    {
        _mocker.GetMock<IYouTubeVideoStatusReader>()
            .Setup(r => r.ReadAsync(It.IsAny<IEnumerable<string>>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((IEnumerable<string> ids, int _, CancellationToken _) => new YouTubeStatusReadResult(
                ids.Distinct().ToDictionary(id => id, id => new YouTubeUploadSignal(id, YouTubeUploadState.NotReturned)),
                Calls: 1, QuotaUnits: 1, QuotaExhausted: false, BudgetReached: false));
        _mocker.GetMock<IPodcastRepository>()
            .Setup(r => r.GetAllBy(
                It.IsAny<Expression<Func<Podcast, bool>>>(),
                It.IsAny<Expression<Func<Podcast, SpotCheckSeriesRef>>>()))
            .Returns((Expression<Func<Podcast, bool>> where, Expression<Func<Podcast, SpotCheckSeriesRef>> select) =>
                _podcasts.Where(where.Compile()).Select(select.Compile()).ToAsyncEnumerable());
        _mocker.GetMock<ITvShowRepository>()
            .Setup(r => r.GetAllBy(
                It.IsAny<Expression<Func<TvShow, bool>>>(),
                It.IsAny<Expression<Func<TvShow, SpotCheckSeriesRef>>>()))
            .Returns((Expression<Func<TvShow, bool>> where, Expression<Func<TvShow, SpotCheckSeriesRef>> select) =>
                _shows.Where(where.Compile()).Select(select.Compile()).ToAsyncEnumerable());
        _mocker.GetMock<INewsOrganisationRepository>()
            .Setup(r => r.GetAllBy(
                It.IsAny<Expression<Func<NewsOrganisation, bool>>>(),
                It.IsAny<Expression<Func<NewsOrganisation, SpotCheckSeriesRef>>>()))
            .Returns((Expression<Func<NewsOrganisation, bool>> where,
                    Expression<Func<NewsOrganisation, SpotCheckSeriesRef>> select) =>
                _organisations.Where(where.Compile()).Select(select.Compile()).ToAsyncEnumerable());
        _mocker.GetMock<IEpisodeRepository>()
            .Setup(r => r.GetByPodcastId(It.IsAny<Guid>(), It.IsAny<Expression<Func<Episode, bool>>>()))
            .Returns((Guid id, Expression<Func<Episode, bool>> where) =>
                _episodes[id].Where(where.Compile()).ToAsyncEnumerable());
        _mocker.GetMock<ITvShowEpisodeRepository>()
            .Setup(r => r.GetByTvShowId(It.IsAny<Guid>()))
            .Returns((Guid id) => _tvEpisodes[id].ToAsyncEnumerable());
        _mocker.GetMock<INewsReportRepository>()
            .Setup(r => r.GetByNewsOrganisationId(It.IsAny<Guid>()))
            .Returns((Guid id) => _reports[id].ToAsyncEnumerable());
    }

    private Dictionary<string, ServiceLink> YouTubeLink() => new()
    {
        ["youtube"] = new() { Url = _fixture.DefaultYouTubeUrl(_fixture.CreateYouTubeId()) }
    };

    private DateTime RecentRelease() => DomainTestFixture.UtcDaysAgo(3);

    private DateTime OlderRelease() => DomainTestFixture.UtcDaysAgo(400);

    private Episode PodcastEpisode(DateTime release, bool removed = false)
    {
        var youTubeId = _fixture.CreateYouTubeId();
        return new Episode
        {
            Id = _fixture.CreateGuid(),
            Title = _fixture.CreateTitle(),
            ReleaseUtc = release,
            YouTubeId = youTubeId,
            Removed = removed
        };
    }

    private Podcast GivenPodcast(bool removed = false, params Episode[] episodes)
    {
        var podcast = new Podcast { Id = _fixture.CreateGuid(), Name = _fixture.CreateTitle(), Removed = removed };
        _podcasts.Add(podcast);
        _episodes[podcast.Id] = episodes.Length > 0
            ? [.. episodes]
            : [PodcastEpisode(RecentRelease()), PodcastEpisode(OlderRelease())];
        return podcast;
    }

    private IEnumerable<Episode> AllEpisodes => _episodes.Values.SelectMany(x => x);

    private static RemovedContentReportRequest SpotCheck(int sampleSize = 40, int maxSeries = 60, int? seed = 1) =>
        new() { SpotCheck = true, SampleSize = sampleSize, MaxSeries = maxSeries, Seed = seed, SkipThumbnails = true };

    private async Task<(int Exit, string Report)> Run(RemovedContentReportRequest request)
    {
        var sut = _mocker.CreateInstance<RemovedContentReportProcessor>();
        var output = new StringWriter();
        var exit = await sut.Run(request, output);
        return (exit, output.ToString());
    }

    private static int Listed(string report, IEnumerable<Guid> ids) => ids.Count(id => report.Contains(id.ToString()));

    [Fact(DisplayName =
        "A spot check takes half its sample from recent items and half from older ones, never more than asked, " +
        "because removals happen to both and each run must stay cheap.")]
    public async Task sample_is_split_between_recent_and_older()
    {
        // Arrange
        for (var i = 0; i < 5; i++)
        {
            GivenPodcast();
        }

        // Act
        var (exit, report) = await Run(SpotCheck(sampleSize: 4));

        // Assert
        exit.Should().Be(RemovedContentReportProcessor.ExitOk);
        var recent = AllEpisodes.Where(x => x.ReleaseUtc == RecentRelease()).Select(x => x.Id);
        var older = AllEpisodes.Where(x => x.ReleaseUtc == OlderRelease()).Select(x => x.Id);
        Listed(report, recent).Should().Be(2);
        Listed(report, older).Should().Be(2);
    }

    [Fact(DisplayName = "Removed series and removed episodes are never sampled, because they are already dealt with.")]
    public async Task removed_series_and_items_are_not_sampled()
    {
        // Arrange
        var live = PodcastEpisode(RecentRelease());
        var removed = PodcastEpisode(RecentRelease(), removed: true);
        var inRemovedSeries = PodcastEpisode(RecentRelease());
        GivenPodcast(false, live, removed);
        GivenPodcast(true, inRemovedSeries);

        // Act
        var (_, report) = await Run(SpotCheck());

        // Assert
        report.Should().Contain(live.Id.ToString());
        report.Should().NotContain(removed.Id.ToString()).And.NotContain(inRemovedSeries.Id.ToString());
    }

    [Fact(DisplayName =
        "A spot check samples TV episodes and news reports as well as podcast episodes, and names each candidate's " +
        "series so it can be swept.")]
    public async Task every_series_kind_is_sampled()
    {
        // Arrange
        var podcast = GivenPodcast();
        var show = new TvShow(_fixture.CreateTitle());
        _shows.Add(show);
        _tvEpisodes[show.Id] =
        [
            new TvShowEpisode(_fixture.CreateTitle()) { TvShowId = show.Id, Services = YouTubeLink() }
        ];
        var organisation = new NewsOrganisation(_fixture.CreateTitle());
        _organisations.Add(organisation);
        _reports[organisation.Id] =
        [
            new NewsReport(_fixture.CreateTitle())
            {
                NewsOrganisationId = organisation.Id, Services = YouTubeLink()
            }
        ];

        // Act
        var (_, report) = await Run(SpotCheck());

        // Assert
        report.Should()
            .Contain($"--type podcast --id {podcast.Id}")
            .And.Contain($"--type tv-show --id {show.Id}")
            .And.Contain($"--type news-organisation --id {organisation.Id}");
    }

    [Fact(DisplayName =
        "A spot check reads no more series than --max-series, because each series read costs Cosmos request units.")]
    public async Task series_reads_are_capped()
    {
        // Arrange
        for (var i = 0; i < 8; i++)
        {
            GivenPodcast();
        }

        // Act
        await Run(SpotCheck(maxSeries: 3));

        // Assert
        _mocker.GetMock<IEpisodeRepository>().Verify(
            r => r.GetByPodcastId(It.IsAny<Guid>(), It.IsAny<Expression<Func<Episode, bool>>>()), Times.Exactly(3));
    }

    [Fact(DisplayName = "The same seed takes the same sample, so a finding can be checked again.")]
    public async Task seed_repeats_the_sample()
    {
        // Arrange
        for (var i = 0; i < 20; i++)
        {
            GivenPodcast();
        }

        // Act
        var (_, first) = await Run(SpotCheck(sampleSize: 4, seed: 7));
        var (_, second) = await Run(SpotCheck(sampleSize: 4, seed: 7));

        // Assert
        second.Should().Be(first);
        first.Should().Contain("seed 7");
    }

    [Fact(DisplayName =
        "A spot check never reports a publisher purge, because its items come from unrelated series.")]
    public async Task no_series_pattern_across_the_sample()
    {
        // Arrange
        for (var i = 0; i < 10; i++)
        {
            GivenPodcast();
        }

        // Act
        var (_, report) = await Run(SpotCheck());

        // Assert
        report.Should().Contain("LikelyRemoved 20").And.NotContain("publisher purge").And.NotContain("confidence High");
    }

    [Fact(DisplayName =
        "Each spot-check candidate and the run summary are logged at Warning under stable prefixes, so a scheduled " +
        "run can be queried.")]
    public async Task candidates_are_logged_with_stable_prefixes()
    {
        // Arrange
        GivenPodcast();

        // Act
        await Run(SpotCheck());

        // Assert
        VerifyWarning("RemovedContentSpotCheck.Candidate", Times.Exactly(2));
        VerifyWarning("RemovedContentSpotCheck.Summary", Times.Once());
    }

    [Theory(DisplayName =
        "A spot check given a series selector or a sample below one exits 2 and reads nothing, because the request " +
        "is not clear.")]
    [InlineData("tv-show", 40)]
    [InlineData(null, 0)]
    public async Task unclear_spot_check_reads_nothing(string? type, int sampleSize)
    {
        // Arrange
        var request = SpotCheck(sampleSize);
        request.Type = type;

        // Act
        var (exit, _) = await Run(request);

        // Assert
        exit.Should().Be(RemovedContentReportProcessor.ExitPodcastNotResolved);
        _mocker.GetMock<IPodcastRepository>().Invocations.Should().BeEmpty();
        _mocker.GetMock<ITvShowRepository>().Invocations.Should().BeEmpty();
    }

    [Fact(DisplayName = "A spot check only reads: every repository call is a Get, because it is report only.")]
    public async Task spot_check_only_reads()
    {
        // Arrange
        GivenPodcast();

        // Act
        await Run(SpotCheck());

        // Assert
        var calls = _mocker.GetMock<IPodcastRepository>().Invocations
            .Concat(_mocker.GetMock<IEpisodeRepository>().Invocations)
            .Concat(_mocker.GetMock<ITvShowRepository>().Invocations)
            .Concat(_mocker.GetMock<INewsOrganisationRepository>().Invocations)
            .Select(i => i.Method.Name)
            .ToArray();
        calls.Should().NotBeEmpty().And.OnlyContain(name => name.StartsWith("Get"));
    }

    private void VerifyWarning(string prefix, Times times) =>
        _mocker.GetMock<ILogger<RemovedContentReportProcessor>>().Verify(
            x => x.Log(
                LogLevel.Warning,
                It.IsAny<EventId>(),
                It.Is<It.IsAnyType>((state, _) => state!.ToString()!.StartsWith(prefix)),
                It.IsAny<Exception?>(),
                It.IsAny<Func<It.IsAnyType, Exception?, string>>()),
            times);
}
