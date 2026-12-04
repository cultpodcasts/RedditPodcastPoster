using System.Net;
using System.Text.Json;
using Api.Dtos;
using Api.Handlers;
using Api.Handlers.Podcasts;
using Api.Models;
using Api.Services.Podcasts;
using FluentAssertions;
using Moq;
using Moq.AutoMock;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.Indexing.Models;
using RedditPodcastPoster.Models.Catalogue;
using RedditPodcastPoster.PodcastServices.Abstractions.Models;
using Xunit;

namespace FunctionHost.Tests.Api.Handlers;

public class IndexPodcastHandlerTests
{
    private readonly DomainTestFixture _fixture = new();
    private readonly AutoMocker _mocker = new();
    private readonly Mock<IHandlerContext> _ctx;
    private PodcastIndexResult _result = new(PodcastIndexStatus.Ok);
    private PodcastIndexPreviewResult _previewResult = new(PodcastIndexStatus.Ok);

    public IndexPodcastHandlerTests()
    {
        _mocker.GetMock<IPodcastIndexService>()
            .Setup(s => s.IndexAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => _result);
        _mocker.GetMock<IPodcastIndexService>()
            .Setup(s => s.IndexBacklogAsync(It.IsAny<string>(), It.IsAny<CancellationToken>(), It.IsAny<bool>()))
            .ReturnsAsync(() => _result);
        _mocker.GetMock<IPodcastIndexService>()
            .Setup(s => s.PreviewBacklogAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => _previewResult);
        _ctx = _mocker.GetMock<IHandlerContext>();
    }

    [Fact(DisplayName =
        "A busy on-demand podcast index is a 409 { reason: indexingInProgress } with the same rejection body as " +
        "catalogue, because the curator must not start a second overlapping pass.")]
    public async Task already_running_is_409_indexing_in_progress()
    {
        // Arrange
        _result = new PodcastIndexResult(PodcastIndexStatus.AlreadyRunning);

        // Act
        var sut = _mocker.CreateInstance<IndexPodcastHandler>();
        await sut.Handle(_ctx.Object, _fixture.CreateTitle(), CancellationToken.None);

        // Assert
        _ctx.Verify(x => x.Conflict(
            It.Is<CatalogueIndexRejection>(r =>
                r.Reason == CatalogueIndexRejection.IndexingInProgress &&
                r.Message == CatalogueIndexRejection.IndexingInProgressMessage),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact(DisplayName =
        "A timed-out on-demand podcast index is a 504 { reason: TimedOut } with the same rejection body as catalogue, " +
        "not a 500, because running out of time is not a fault.")]
    public async Task timed_out_is_504_with_reason()
    {
        // Arrange
        _result = new PodcastIndexResult(PodcastIndexStatus.TimedOut);

        // Act
        var sut = _mocker.CreateInstance<IndexPodcastHandler>();
        await sut.Handle(_ctx.Object, _fixture.CreateTitle(), CancellationToken.None);

        // Assert
        _ctx.Verify(x => x.Json(HttpStatusCode.GatewayTimeout,
            It.Is<CatalogueIndexRejection>(r =>
                r.Reason == CatalogueIndexRejection.TimedOut &&
                r.Message == CatalogueIndexRejection.TimedOutMessage),
            It.IsAny<CancellationToken>()), Times.Once);
        _ctx.Verify(x => x.InternalError(It.IsAny<object>(), It.IsAny<CancellationToken>()), Times.Never);
        CatalogueIndexRejection.TimedOutMessage.Should().NotContain("was saved");
    }

    [Fact(DisplayName =
        "When the controller routes backlog index, the handler calls IndexBacklogAsync so Azure walks the full catalogue.")]
    public async Task backlog_route_calls_index_backlog_async()
    {
        // Arrange
        _result = new PodcastIndexResult(PodcastIndexStatus.AlreadyRunning);
        var podcastName = _fixture.CreateTitle();

        // Act
        var sut = _mocker.CreateInstance<IndexPodcastHandler>();
        await sut.HandleBacklog(_ctx.Object, new PodcastBacklogIndexRequest(podcastName), CancellationToken.None);

        // Assert
        _mocker.GetMock<IPodcastIndexService>().Verify(
            s => s.IndexBacklogAsync(podcastName, It.IsAny<CancellationToken>(), false),
            Times.Once);
        _mocker.GetMock<IPodcastIndexService>().Verify(
            s => s.IndexAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()),
            Times.Never);
        _ctx.Verify(c => c.Query(It.IsAny<string>()), Times.Never);
    }

    [Fact(DisplayName =
        "When HandleBacklog receives RequirePreview=true, it forwards requirePreview to IndexBacklogAsync so an expired preview does not fall back to a slow walk.")]
    public async Task backlog_route_forwards_require_preview_flag()
    {
        // Arrange
        _result = new PodcastIndexResult(PodcastIndexStatus.PreviewExpired);
        var podcastName = _fixture.CreateTitle();

        // Act
        var sut = _mocker.CreateInstance<IndexPodcastHandler>();
        await sut.HandleBacklog(_ctx.Object, new PodcastBacklogIndexRequest(podcastName, RequirePreview: true), CancellationToken.None);

        // Assert
        _mocker.GetMock<IPodcastIndexService>().Verify(
            s => s.IndexBacklogAsync(podcastName, It.IsAny<CancellationToken>(), true),
            Times.Once);
        _ctx.Verify(x => x.Conflict(
            It.Is<CatalogueIndexRejection>(r =>
                r.Reason == CatalogueIndexRejection.PreviewExpired &&
                r.Message == CatalogueIndexRejection.PreviewExpiredMessage),
            It.IsAny<CancellationToken>()), Times.Once);
        _ctx.Verify(x => x.InternalError(It.IsAny<object>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact(DisplayName =
        "When the controller routes default hub Index, the handler calls IndexAsync so ReleasedDaysAgo lookback stays.")]
    public async Task default_route_calls_index_async()
    {
        // Arrange
        _result = new PodcastIndexResult(PodcastIndexStatus.AlreadyRunning);
        var podcastName = _fixture.CreateTitle();

        // Act
        var sut = _mocker.CreateInstance<IndexPodcastHandler>();
        await sut.Handle(_ctx.Object, podcastName, CancellationToken.None);

        // Assert
        _mocker.GetMock<IPodcastIndexService>().Verify(
            s => s.IndexAsync(podcastName, It.IsAny<CancellationToken>()),
            Times.Once);
        _mocker.GetMock<IPodcastIndexService>().Verify(
            s => s.IndexBacklogAsync(It.IsAny<string>(), It.IsAny<CancellationToken>(), It.IsAny<bool>()),
            Times.Never);
        _ctx.Verify(c => c.Query(It.IsAny<string>()), Times.Never);
    }

    [Fact(DisplayName =
        "A backlog preview answers 200 with the new and ignored episode counts and runs no index, because the confirmation is a query that changes nothing.")]
    public async Task backlog_preview_ok_returns_counts_and_never_indexes()
    {
        // Arrange
        var preview = new IndexPreviewResponse(IndexStatus.Performed, _fixture.Create<int>() % 500 + 1, 3);
        _previewResult = new PodcastIndexPreviewResult(PodcastIndexStatus.Ok, preview);
        var podcastName = _fixture.CreateTitle();

        // Act
        var sut = _mocker.CreateInstance<IndexPodcastHandler>();
        await sut.HandleBacklogPreview(_ctx.Object, podcastName, CancellationToken.None);

        // Assert
        _ctx.Verify(x => x.Ok(
            It.Is<IndexPodcastBacklogPreviewResponse>(r =>
                r.NewEpisodeCount == preview.NewEpisodeCount &&
                r.IgnoredEpisodeCount == preview.IgnoredEpisodeCount),
            It.IsAny<CancellationToken>()), Times.Once);
        _mocker.GetMock<IPodcastIndexService>().Verify(
            s => s.PreviewBacklogAsync(podcastName, It.IsAny<CancellationToken>()),
            Times.Once);
        _mocker.GetMock<IPodcastIndexService>().Verify(
            s => s.IndexBacklogAsync(It.IsAny<string>(), It.IsAny<CancellationToken>(), It.IsAny<bool>()),
            Times.Never);
    }

    [Fact(DisplayName =
        "A backlog preview of an unknown podcast is a 404 carrying the index status, because the curator must see the podcast was not found.")]
    public async Task backlog_preview_not_found_is_404()
    {
        // Arrange
        _previewResult = new PodcastIndexPreviewResult(
            PodcastIndexStatus.NotFound,
            new IndexPreviewResponse(IndexStatus.NotFound));

        // Act
        var sut = _mocker.CreateInstance<IndexPodcastHandler>();
        await sut.HandleBacklogPreview(_ctx.Object, _fixture.CreateTitle(), CancellationToken.None);

        // Assert
        _ctx.Verify(x => x.NotFound(
            It.Is<IndexPodcastResponse>(r => r.IndexStatus == IndexStatus.NotFound),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact(DisplayName =
        "A backlog preview of a podcast the index would not run on is a 400 carrying the index status, because there is nothing to confirm.")]
    public async Task backlog_preview_not_performed_is_400()
    {
        // Arrange
        _previewResult = new PodcastIndexPreviewResult(
            PodcastIndexStatus.BadRequest,
            new IndexPreviewResponse(IndexStatus.NotPerformed));

        // Act
        var sut = _mocker.CreateInstance<IndexPodcastHandler>();
        await sut.HandleBacklogPreview(_ctx.Object, _fixture.CreateTitle(), CancellationToken.None);

        // Assert
        _ctx.Verify(x => x.BadRequest(
            It.Is<IndexPodcastResponse>(r => r.IndexStatus == IndexStatus.NotPerformed),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact(DisplayName =
        "A timed-out backlog preview is a 504 { reason: TimedOut } whose message says the catalogue walk ran out of time and nothing was counted or saved, not a 500, because running out of time is not a fault and the curator needs to know what happened.")]
    public async Task backlog_preview_timed_out_is_504_with_reason()
    {
        // Arrange
        _previewResult = new PodcastIndexPreviewResult(
            PodcastIndexStatus.TimedOut,
            new IndexPreviewResponse(IndexStatus.TimedOut));

        // Act
        var sut = _mocker.CreateInstance<IndexPodcastHandler>();
        await sut.HandleBacklogPreview(_ctx.Object, _fixture.CreateTitle(), CancellationToken.None);

        // Assert
        _ctx.Verify(x => x.Json(HttpStatusCode.GatewayTimeout,
            It.Is<CatalogueIndexRejection>(r =>
                r.Reason == CatalogueIndexRejection.TimedOut &&
                r.Message == CatalogueIndexRejection.BacklogPreviewTimedOutMessage),
            It.IsAny<CancellationToken>()), Times.Once);
        _ctx.Verify(x => x.InternalError(It.IsAny<object>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact(DisplayName =
        "A timed-out backlog confirm is a 504 { reason: TimedOut } whose message says some episodes may be saved, notes pull-indexer search sync, and explains retrying confirm or re-previewing within the lifetime (#1656).")]
    public async Task backlog_confirm_timed_out_is_504_with_an_actionable_message()
    {
        // Arrange
        _result = new PodcastIndexResult(PodcastIndexStatus.TimedOut);

        // Act
        var sut = _mocker.CreateInstance<IndexPodcastHandler>();
        await sut.HandleBacklog(_ctx.Object, new PodcastBacklogIndexRequest(_fixture.CreateTitle()), CancellationToken.None);

        // Assert
        _ctx.Verify(x => x.Json(HttpStatusCode.GatewayTimeout,
            It.Is<CatalogueIndexRejection>(r =>
                r.Reason == CatalogueIndexRejection.TimedOut &&
                r.Message == CatalogueIndexRejection.BacklogTimedOutMessage),
            It.IsAny<CancellationToken>()), Times.Once);
        _ctx.Verify(x => x.InternalError(It.IsAny<object>(), It.IsAny<CancellationToken>()), Times.Never);
        CatalogueIndexRejection.BacklogTimedOutMessage.Should().Contain("preview");
        CatalogueIndexRejection.BacklogTimedOutMessage.Should().Contain("some of the episodes may already be saved");
        CatalogueIndexRejection.BacklogTimedOutMessage.Should().Contain("pull-indexer run");
    }

    [Fact(DisplayName =
        "The backlog confirm's timed-out message names the same number of minutes as the preview hand-off lifetime, because it tells the curator how long a preview stays usable.")]
    public void backlog_timed_out_message_names_the_handoff_lifetime()
    {
        // Arrange
        var minutes = TimeSpan.FromSeconds(IndexPreviewHandoff.LifetimeSeconds).TotalMinutes;

        // Act
        var message = CatalogueIndexRejection.BacklogTimedOutMessage;

        // Assert
        message.Should().Contain($"{minutes} minutes");
        CatalogueIndexRejection.PreviewExpiredMessage.Should().Contain($"{minutes} minutes");
    }

    [Fact(DisplayName =
        "A backlog preview that kept its episodes answers when they expire and the freshness note that later episodes are not included, because the confirmation's \"N new episodes\" must match what the confirm saves.")]
    public async Task backlog_preview_that_kept_its_episodes_states_the_freshness_contract()
    {
        // Arrange
        var expires = DomainTestFixture.UtcDaysFromNow(1);
        _previewResult = new PodcastIndexPreviewResult(
            PodcastIndexStatus.Ok,
            new IndexPreviewResponse(IndexStatus.Performed, 2, 0, expires));

        // Act
        var sut = _mocker.CreateInstance<IndexPodcastHandler>();
        await sut.HandleBacklogPreview(_ctx.Object, _fixture.CreateTitle(), CancellationToken.None);

        // Assert
        _ctx.Verify(x => x.Ok(
            It.Is<IndexPodcastBacklogPreviewResponse>(r =>
                r.PreviewExpiresUtc == expires &&
                r.Message == IndexPodcastBacklogPreviewResponse.FreshnessNote),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact(DisplayName =
        "A backlog preview that could not keep its episodes answers no expiry and no freshness note, because the confirm will then discover for itself and the note would be untrue.")]
    public async Task backlog_preview_that_kept_nothing_states_no_freshness_contract()
    {
        // Arrange
        _previewResult = new PodcastIndexPreviewResult(
            PodcastIndexStatus.Ok,
            new IndexPreviewResponse(IndexStatus.Performed, 2, 0));

        // Act
        var sut = _mocker.CreateInstance<IndexPodcastHandler>();
        await sut.HandleBacklogPreview(_ctx.Object, _fixture.CreateTitle(), CancellationToken.None);

        // Assert
        _ctx.Verify(x => x.Ok(
            It.Is<IndexPodcastBacklogPreviewResponse>(r => r.PreviewExpiresUtc == null && r.Message == null),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact(DisplayName =
        "A backlog confirm that saved its preview's episodes answers usedPreview with the note that later episodes are not included, because the curator must be told the run matched the count and not what was published since.")]
    public async Task backlog_confirm_that_used_the_preview_says_so()
    {
        // Arrange
        _result = new PodcastIndexResult(
            PodcastIndexStatus.Ok,
            new IndexResponse(IndexStatus.Performed, [], UsedPreviewHandoff: true));

        // Act
        var sut = _mocker.CreateInstance<IndexPodcastHandler>();
        await sut.HandleBacklog(_ctx.Object, new PodcastBacklogIndexRequest(_fixture.CreateTitle()), CancellationToken.None);

        // Assert
        _ctx.Verify(x => x.Ok(
            It.Is<IndexPodcastResponse>(r =>
                r.UsedPreview && r.Message == IndexPodcastResponse.UsedPreviewMessage),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact(DisplayName =
        "A backlog confirm that discovered for itself answers no usedPreview and no note, because the note about the preview's episodes would be untrue.")]
    public async Task backlog_confirm_that_discovered_for_itself_says_nothing_about_a_preview()
    {
        // Arrange
        _result = new PodcastIndexResult(
            PodcastIndexStatus.Ok,
            new IndexResponse(IndexStatus.Performed, []));

        // Act
        var sut = _mocker.CreateInstance<IndexPodcastHandler>();
        await sut.HandleBacklog(_ctx.Object, new PodcastBacklogIndexRequest(_fixture.CreateTitle()), CancellationToken.None);

        // Assert
        _ctx.Verify(x => x.Ok(
            It.Is<IndexPodcastResponse>(r => !r.UsedPreview && r.Message == null),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact(DisplayName =
        "The index response omits usedPreview and message from its JSON unless a preview was used, because the existing clients of every other index must see the unchanged body.")]
    public void index_response_omits_preview_members_unless_used()
    {
        // Arrange
        var plain = new IndexPodcastResponse { IndexStatus = IndexStatus.Performed };
        var used = new IndexPodcastResponse
        {
            IndexStatus = IndexStatus.Performed,
            UsedPreview = true,
            Message = IndexPodcastResponse.UsedPreviewMessage
        };

        // Act
        var plainJson = JsonSerializer.SerializeToNode(plain)!.AsObject();
        var usedJson = JsonSerializer.SerializeToNode(used)!.AsObject();

        // Assert
        plainJson.ContainsKey("usedPreview").Should().BeFalse();
        plainJson.ContainsKey("message").Should().BeFalse();
        usedJson["usedPreview"]!.GetValue<bool>().Should().BeTrue();
        usedJson["message"]!.GetValue<string>().Should().Be(IndexPodcastResponse.UsedPreviewMessage);
    }
}
