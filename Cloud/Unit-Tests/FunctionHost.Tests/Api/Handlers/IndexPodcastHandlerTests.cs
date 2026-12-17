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

    private void Enqueue(PodcastBacklogConfirmEnqueueStatus status, Guid? jobId = null) =>
        _mocker.GetMock<IPodcastBacklogConfirmEnqueueService>()
            .Setup(s => s.EnqueueAsync(It.IsAny<PodcastBacklogIndexRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new PodcastBacklogConfirmEnqueueResult(
                status, jobId, _fixture.CreateGuid(), "name", DomainTestFixture.UtcDaysAgo(1)));

    [Fact(DisplayName =
        "An accepted backlog confirm is always a 202 whose body carries the job id and the status path, never a 200 " +
        "with the indexed episodes, because the command only acknowledges and the client GETs the status (CQRS).")]
    public async Task backlog_confirm_is_accepted_with_job_id_and_status_path()
    {
        // Arrange
        var jobId = _fixture.CreateGuid();
        Enqueue(PodcastBacklogConfirmEnqueueStatus.Queued, jobId);

        // Act
        await _mocker.CreateInstance<IndexPodcastHandler>()
            .HandleBacklog(_ctx.Object, new PodcastBacklogIndexRequest("name"), CancellationToken.None);

        // Assert
        _ctx.Verify(x => x.Accepted(
            It.Is<IndexPodcastBacklogAcceptedResponse>(r =>
                r.JobId == jobId && r.Status == "Queued" && r.StatusPath == "podcast/index/name/backlog/status"),
            It.IsAny<CancellationToken>()), Times.Once);
        _ctx.Verify(x => x.Ok(It.IsAny<object>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    private void Shim(PodcastIndexResult? result) =>
        _mocker.GetMock<IPodcastBacklogConfirmSyncShim>()
            .Setup(s => s.TryRunAsync(It.IsAny<PodcastBacklogIndexRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(result);

    [Fact(DisplayName =
        "When the TEMPORARY sync shim ran the confirm inline, the backlog confirm answers the old 200 IndexPodcastResponse " +
        "and never accepts a job, because an old caller without Prefer: respond-async still binds that body (#1842).")]
    public async Task backlog_confirm_inline_answers_the_old_200_and_enqueues_nothing()
    {
        // Arrange
        var episode = _fixture.CreateEpisode();
        Shim(new PodcastIndexResult(
            PodcastIndexStatus.Ok,
            new IndexResponse(IndexStatus.Performed, [new IndexedEpisode(episode, true, false, false)])));

        // Act
        await _mocker.CreateInstance<IndexPodcastHandler>()
            .HandleBacklog(_ctx.Object, new PodcastBacklogIndexRequest("name"), CancellationToken.None);

        // Assert
        _ctx.Verify(x => x.Ok(
            It.Is<IndexPodcastResponse>(r =>
                r.IndexStatus == IndexStatus.Performed && r.IndexedEpisodes!.Length == 1),
            It.IsAny<CancellationToken>()), Times.Once);
        _ctx.Verify(x => x.Accepted(It.IsAny<object>(), It.IsAny<CancellationToken>()), Times.Never);
        _mocker.GetMock<IPodcastBacklogConfirmEnqueueService>().VerifyNoOtherCalls();
    }

    [Fact(DisplayName =
        "A lease held during the inline shim run is the unchanged 409 { reason: indexingInProgress }, because the shim " +
        "must not change any rejection contract.")]
    public async Task backlog_confirm_inline_lease_held_is_the_409()
    {
        // Arrange
        Shim(new PodcastIndexResult(PodcastIndexStatus.AlreadyRunning));

        // Act
        await _mocker.CreateInstance<IndexPodcastHandler>()
            .HandleBacklog(_ctx.Object, new PodcastBacklogIndexRequest("name"), CancellationToken.None);

        // Assert
        _ctx.Verify(x => x.Conflict(
            It.Is<CatalogueIndexRejection>(r => r.Reason == CatalogueIndexRejection.IndexingInProgress),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact(DisplayName =
        "When the shim steps aside (header present, large backlog, switch off) the backlog confirm is the 202 job exactly " +
        "as in #1668, and the request carries the Prefer flag to the shim.")]
    public async Task backlog_confirm_shim_stepping_aside_is_the_202_job()
    {
        // Arrange
        Shim(null);
        Enqueue(PodcastBacklogConfirmEnqueueStatus.Queued, _fixture.CreateGuid());
        var request = new PodcastBacklogIndexRequest("name", false, PreferRespondAsync: true);

        // Act
        await _mocker.CreateInstance<IndexPodcastHandler>().HandleBacklog(_ctx.Object, request, CancellationToken.None);

        // Assert
        _ctx.Verify(x => x.Accepted(It.IsAny<IndexPodcastBacklogAcceptedResponse>(), It.IsAny<CancellationToken>()),
            Times.Once);
        _mocker.GetMock<IPodcastBacklogConfirmSyncShim>().Verify(
            s => s.TryRunAsync(request, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact(DisplayName =
        "A backlog confirm of an expired preview is still a 409 { reason: previewExpired } and a busy podcast a 409 " +
        "indexingInProgress, because the old rejection contract is preserved on the asynchronous path.")]
    public async Task backlog_confirm_keeps_the_409_contracts()
    {
        // Arrange
        var sut = _mocker.CreateInstance<IndexPodcastHandler>();

        // Act
        Enqueue(PodcastBacklogConfirmEnqueueStatus.PreviewExpired);
        await sut.HandleBacklog(_ctx.Object, new PodcastBacklogIndexRequest("name", true), CancellationToken.None);
        Enqueue(PodcastBacklogConfirmEnqueueStatus.AlreadyRunning);
        await sut.HandleBacklog(_ctx.Object, new PodcastBacklogIndexRequest("name", true), CancellationToken.None);

        // Assert
        _ctx.Verify(x => x.Conflict(
            It.Is<CatalogueIndexRejection>(r => r.Reason == CatalogueIndexRejection.PreviewExpired),
            It.IsAny<CancellationToken>()), Times.Once);
        _ctx.Verify(x => x.Conflict(
            It.Is<CatalogueIndexRejection>(r => r.Reason == CatalogueIndexRejection.IndexingInProgress),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact(DisplayName =
        "A backlog confirm for an unknown podcast is a 404, one that cannot be indexed a 400 and a failed accept a 500, " +
        "as the synchronous confirm answered.")]
    public async Task backlog_confirm_keeps_404_400_500()
    {
        // Arrange
        var sut = _mocker.CreateInstance<IndexPodcastHandler>();

        // Act
        Enqueue(PodcastBacklogConfirmEnqueueStatus.NotFound);
        await sut.HandleBacklog(_ctx.Object, new PodcastBacklogIndexRequest("name"), CancellationToken.None);
        Enqueue(PodcastBacklogConfirmEnqueueStatus.NotPerformed);
        await sut.HandleBacklog(_ctx.Object, new PodcastBacklogIndexRequest("name"), CancellationToken.None);
        Enqueue(PodcastBacklogConfirmEnqueueStatus.Failed);
        await sut.HandleBacklog(_ctx.Object, new PodcastBacklogIndexRequest("name"), CancellationToken.None);

        // Assert
        _ctx.Verify(x => x.NotFound(It.IsAny<object>(), It.IsAny<CancellationToken>()), Times.Once);
        _ctx.Verify(x => x.BadRequest(It.IsAny<object>(), It.IsAny<CancellationToken>()), Times.Once);
        _ctx.Verify(x => x.InternalError(It.IsAny<object>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact(DisplayName =
        "The backlog status query answers 200 with the job read model for any known podcast (Idle included) and 404 " +
        "for an unknown one, and never changes state.")]
    public async Task backlog_status_is_a_query()
    {
        // Arrange
        var statusService = _mocker.GetMock<IPodcastBacklogConfirmStatusService>();
        statusService.SetupSequence(s => s.GetAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new PodcastBacklogConfirmJobStatusResult(PodcastBacklogConfirmJobQueryStatus.Running, TotalEpisodes: 9))
            .ReturnsAsync(new PodcastBacklogConfirmJobStatusResult(PodcastBacklogConfirmJobQueryStatus.NotFound));
        var sut = _mocker.CreateInstance<IndexPodcastHandler>();

        // Act
        await sut.HandleBacklogStatus(_ctx.Object, "name", CancellationToken.None);
        await sut.HandleBacklogStatus(_ctx.Object, "name", CancellationToken.None);

        // Assert
        _ctx.Verify(x => x.Ok(
            It.Is<IndexPodcastBacklogJobStatusResponse>(r => r.Status == "Running" && r.TotalEpisodes == 9),
            It.IsAny<CancellationToken>()), Times.Once);
        _ctx.Verify(x => x.NotFound(It.IsAny<object>(), It.IsAny<CancellationToken>()), Times.Once);
        _mocker.GetMock<IPodcastBacklogConfirmEnqueueService>().VerifyNoOtherCalls();
    }

    [Fact(DisplayName =
        "The catch-all route resolver hands GET podcast/index/{name}/backlog/status to the status query, like the " +
        "preview route, so a catch-all that steals the typed route still answers it (#1629 pattern).")]
    public void catch_all_resolves_the_backlog_status_route()
    {
        // Arrange
        const string identifier = "index/My Show/backlog/status";

        // Act
        var resolution = PodcastGetRouteResolver.ForCatchAll(identifier);

        // Assert
        resolution.ContinuesAs.Should().Be(PodcastGetContinuation.IndexBacklogStatus);
        resolution.HandlerRequest.PodcastName.Should().Be("My Show");
    }
}
