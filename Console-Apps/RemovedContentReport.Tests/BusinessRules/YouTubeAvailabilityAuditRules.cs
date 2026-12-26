using AutoFixture;
using FluentAssertions;
using Moq;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RemovedContentReport.Availability;
using RemovedContentReport.Detection;
using Xunit;

namespace RemovedContentReport.Tests.BusinessRules;

/// <summary>#2145: the read-only availability check of the catalogue's video ids.</summary>
public class YouTubeAvailabilityAuditRules
{
    private readonly DomainTestFixture _fixture = new();
    private readonly Mock<IYouTubeOEmbedClient> _oEmbed = new();
    private readonly Mock<IYouTubeVideoStatusReader> _videos = new();
    private readonly InMemoryStore _store = new();
    private readonly List<TimeSpan> _pauses = [];
    private readonly StringWriter _output = new();

    private CatalogueVideoItem Item(string kind = "Film", params string[] alternates) =>
        new(Guid.NewGuid().ToString(), kind, _fixture.CreateTitle(4), _fixture.CreateYouTubeId(), alternates,
            "2024-01-02");

    private void Answers(string videoId, int? status) =>
        _oEmbed.Setup(x => x.GetStatusAsync(videoId, It.IsAny<CancellationToken>())).ReturnsAsync(status);

    private void VideosListSays(string videoId, YouTubeUploadState state) =>
        _videos.Setup(x => x.ReadAsync(It.IsAny<IEnumerable<string>>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new YouTubeStatusReadResult(
                new Dictionary<string, YouTubeUploadSignal> { [videoId] = new(videoId, state) }, 1, 1, false, false));

    private Task<int> Run(RemovedContentReportRequest request, params CatalogueVideoItem[] items) =>
        new AvailabilityAuditProcessor(
                _oEmbed.Object,
                _store,
                new Lazy<IYouTubeVideoStatusReader>(() => _videos.Object),
                (pause, _) =>
                {
                    _pauses.Add(pause);
                    return Task.CompletedTask;
                })
            .Run(items, request, _output);

    private string RowFor(CatalogueVideoItem item) =>
        _output.ToString().Split(Environment.NewLine).SingleOrDefault(x => x.Contains(item.Id)) ?? string.Empty;

    [Theory(DisplayName =
        "A video YouTube does not find is dead; a refused one is only listed as needing a look, never as dead.")]
    [InlineData(404, "| dead |")]
    [InlineData(401, "| needs a look |")]
    [InlineData(403, "| needs a look |")]
    public async Task refused_is_not_dead(int status, string verdict)
    {
        // Arrange
        var item = Item();
        Answers(item.PrimaryYouTubeId, status);

        // Act
        await Run(new RemovedContentReportRequest(), item);

        // Assert
        RowFor(item).Should().Contain(verdict);
    }

    [Theory(DisplayName =
        "The second check, asked for, calls a refused video dead only when videos.list shows it private, deleted or " +
        "gone; one that only cannot be shown elsewhere is available, and a failed check needs a look.")]
    [InlineData(YouTubeUploadState.NotReturned, "| dead |")]
    [InlineData(YouTubeUploadState.Private, "| dead |")]
    [InlineData(YouTubeUploadState.Available, "")]
    [InlineData(YouTubeUploadState.Error, "| needs a look |")]
    public async Task second_check_decides_refused(YouTubeUploadState state, string verdict)
    {
        // Arrange
        var item = Item();
        Answers(item.PrimaryYouTubeId, 403);
        VideosListSays(item.PrimaryYouTubeId, state);

        // Act
        await Run(new RemovedContentReportRequest { SecondCheck = true }, item);

        // Assert
        if (verdict.Length == 0)
        {
            RowFor(item).Should().BeEmpty();
        }
        else
        {
            RowFor(item).Should().Contain(verdict);
        }
    }

    [Fact(DisplayName = "Without --second-check no YouTube Data API call is made.")]
    public async Task no_data_api_by_default()
    {
        // Arrange
        var item = Item();
        Answers(item.PrimaryYouTubeId, 403);

        // Act
        await Run(new RemovedContentReportRequest(), item);

        // Assert
        _videos.VerifyNoOtherCalls();
    }

    [Fact(DisplayName = "A dead primary with a live alternate is reported as such, with the alternate to promote.")]
    public async Task live_alternate_is_named()
    {
        // Arrange
        var alternate = _fixture.CreateYouTubeId();
        var item = Item("Film", alternate);
        Answers(item.PrimaryYouTubeId, 404);
        Answers(alternate, 200);

        // Act
        await Run(new RemovedContentReportRequest(), item);

        // Assert
        RowFor(item).Should().Contain(alternate).And.Contain("promote the live alternate");
    }

    [Theory(DisplayName =
        "A dead primary is only told to be replaced or removed when every alternate is dead; an alternate that was " +
        "not checked, was refused or gave another answer is to be checked first.")]
    [InlineData(404, 100, "curator: replace or remove", "| none |")]
    [InlineData(403, 100, "check the alternate first", "needs a look: ")]
    [InlineData(400, 100, "check the alternate first", "other: ")]
    [InlineData(200, 1, "check the alternate first (run again)", "unchecked: ")]
    public async Task removal_waits_for_every_alternate(int alternateStatus, int maxChecks, string next, string state)
    {
        // Arrange
        var alternate = _fixture.CreateYouTubeId();
        var item = Item("Film", alternate);
        Answers(item.PrimaryYouTubeId, 404);
        Answers(alternate, alternateStatus);

        // Act
        await Run(new RemovedContentReportRequest { MaxChecks = maxChecks }, item);

        // Assert
        RowFor(item).Should().Contain(next).And.Contain(state);
    }

    [Theory(DisplayName =
        "A primary that gives any other answer, or none, is listed as other with the answer counted, never as dead, " +
        "and is asked again later.")]
    [InlineData(400, "400 x1")]
    [InlineData(null, "no answer x1")]
    public async Task other_answers_are_listed(int? status, string counted)
    {
        // Arrange
        var item = Item();
        Answers(item.PrimaryYouTubeId, status);

        // Act
        await Run(new RemovedContentReportRequest(), item);

        // Assert
        RowFor(item).Should().Contain("| other |").And.NotContain("dead");
        _output.ToString().Should().Contain($"Other answers: {counted}.").And.Contain("| Film | 1 | 0 | 0 | 0 | 1 | 0 |");
        _store.Answers.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "Each distinct video is asked about once, at least 1.2 seconds apart, however small a delay is asked for.")]
    public async Task one_call_per_video_and_paced()
    {
        // Arrange
        var first = Item();
        var second = Item();
        var sameVideo = first with { Id = Guid.NewGuid().ToString() };
        Answers(first.PrimaryYouTubeId, 200);
        Answers(second.PrimaryYouTubeId, 200);

        // Act
        await Run(new RemovedContentReportRequest { DelayMilliseconds = 1 }, first, second, sameVideo);

        // Assert
        _oEmbed.Verify(x => x.GetStatusAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Exactly(2));
        _pauses.Should().Equal(TimeSpan.FromMilliseconds(1200));
    }

    [Fact(DisplayName = "A video answered by an earlier run is not asked about again.")]
    public async Task resumes_from_earlier_answers()
    {
        // Arrange
        var item = Item();
        _store.Answers[item.PrimaryYouTubeId] = OEmbedOutcome.Unavailable;

        // Act
        await Run(new RemovedContentReportRequest(), item);

        // Assert
        _oEmbed.VerifyNoOtherCalls();
        RowFor(item).Should().Contain("| dead |");
    }

    [Theory(DisplayName = "The run stops when YouTube rate limits or fails, and keeps nothing for that video.")]
    [InlineData(429)]
    [InlineData(503)]
    public async Task stops_on_rate_limit(int status)
    {
        // Arrange
        var first = Item();
        var second = Item();
        Answers(first.PrimaryYouTubeId, status);
        Answers(second.PrimaryYouTubeId, status);

        // Act
        var exit = await Run(new RemovedContentReportRequest(), first, second);

        // Assert
        exit.Should().Be(AvailabilityAuditProcessor.ExitStoppedByYouTube);
        _oEmbed.Verify(x => x.GetStatusAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Once);
        _store.Answers.Should().BeEmpty();
    }

    [Fact(DisplayName = "Catalogue items are checked before podcast episodes, within the cap on calls.")]
    public async Task catalogue_first_and_capped()
    {
        // Arrange
        var episode = Item("Episode");
        var film = Item();
        Answers(film.PrimaryYouTubeId, 200);

        // Act
        await Run(new RemovedContentReportRequest { MaxChecks = 1 }, episode, film);

        // Assert
        _store.Answers.Keys.Should().Equal(film.PrimaryYouTubeId);
        _output.ToString().Should().Contain("not checked 1.");
    }

    [Theory(DisplayName =
        "The export is read whether it is a bare array or the wrapped answer of a D1 query; rows without a video " +
        "are left out and each alternate token gives its video id.")]
    [InlineData("[{0}]")]
    [InlineData("{{\"result\":[{{\"results\":[{0}]}}]}}")]
    public void export_shapes_are_read(string shape)
    {
        // Arrange
        var primary = _fixture.CreateYouTubeId();
        var alternate = _fixture.CreateYouTubeId();
        var rows =
            $$"""{"id":"a","kind":"Film","title":"T","youtube_id":"{{primary}}","youtube_alternates":"[\"{{alternate}}|2024-01-01|C\"]","release":"2024-01-02"},{"id":"b","youtube_id":null}""";

        // Act
        var items = CatalogueVideoExport.Read(string.Format(shape, rows));

        // Assert
        items.Should().ContainSingle();
        items[0].PrimaryYouTubeId.Should().Be(primary);
        items[0].AlternateYouTubeIds.Should().Equal(alternate);
    }

    private sealed class InMemoryStore : IAvailabilityResultsStore
    {
        public Dictionary<string, OEmbedOutcome> Answers { get; } = new(StringComparer.Ordinal);

        public IReadOnlyDictionary<string, OEmbedOutcome> Load(string path) => Answers;

        public void Append(string path, string videoId, OEmbedOutcome outcome) => Answers[videoId] = outcome;
    }
}
