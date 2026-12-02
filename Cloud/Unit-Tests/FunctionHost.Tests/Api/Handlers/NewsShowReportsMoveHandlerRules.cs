using Api.Dtos;
using Api.Dtos.Extensions;
using Api.Handlers;
using Api.Handlers.News;
using Api.Models;
using Api.Services.News;
using FluentAssertions;
using Moq;
using Moq.AutoMock;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using Xunit;

namespace FunctionHost.Tests.Api.Handlers;

/// <summary>#1644: status codes and bodies of the report move to a news show.</summary>
public class NewsShowReportsMoveHandlerRules
{
    private readonly DomainTestFixture _fixture = new();
    private readonly AutoMocker _mocker = new();
    private readonly Mock<IHandlerContext> _ctx;

    public NewsShowReportsMoveHandlerRules()
    {
        _ctx = _mocker.GetMock<IHandlerContext>();
        _ctx.Setup(c => c.InternalError(It.IsAny<object>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((object _, CancellationToken _) => null!);
        _ctx.Setup(c => c.Accepted(It.IsAny<object>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((object _, CancellationToken _) => null!);
        _ctx.Setup(c => c.NotFound(It.IsAny<object>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((object _, CancellationToken _) => null!);
        _ctx.Setup(c => c.Conflict(It.IsAny<object>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((object _, CancellationToken _) => null!);
        _ctx.Setup(c => c.BadRequest(It.IsAny<object>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((object _, CancellationToken _) => null!);
    }

    private NewsReportNewsShowMoveCommand Command() =>
        new(_fixture.CreateGuid(), [_fixture.CreateGuid()]);

    private void MoveReturns(NewsReportNewsShowMoveResult result) =>
        _mocker.GetMock<INewsReportNewsShowMoveService>()
            .Setup(s => s.MoveAsync(It.IsAny<NewsReportNewsShowMoveCommand>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(result);

    [Fact(DisplayName =
        "An accepted move responds 202 with the moved and already-moved ids, so a re-send can resume without rewriting.")]
    public async Task accepted_move_returns_202_with_the_outcome()
    {
        // Arrange
        var showId = _fixture.CreateGuid();
        var reportId = _fixture.CreateGuid();
        var alreadyMovedId = _fixture.CreateGuid();
        MoveReturns(new NewsReportNewsShowMoveResult(
            NewsReportNewsShowMoveStatus.Accepted, showId, _fixture.CreateTitle(),
            [reportId], [alreadyMovedId]));
        var sut = _mocker.CreateInstance<PostNewsReportNewsShowMoveHandler>();

        // Act
        await sut.Handle(_ctx.Object, Command(), CancellationToken.None);

        // Assert
        _ctx.Verify(x => x.Accepted(
            It.Is<NewsReportNewsShowMoveResponse>(r =>
                r.TargetNewsShowId == showId &&
                r.MovedReportIds.Single() == reportId &&
                r.AlreadyMovedReportIds.Single() == alreadyMovedId),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact(DisplayName =
        "A refused move responds 409 or 404 with the per-id lists (a transient 409 carries retryable true), an invalid one 400, and a failed one 500.")]
    public async Task refused_and_failed_moves_map_to_their_status_codes()
    {
        // Arrange
        var conflictId = _fixture.CreateGuid();
        var sut = _mocker.CreateInstance<PostNewsReportNewsShowMoveHandler>();

        // Act
        MoveReturns(new NewsReportNewsShowMoveResult(NewsReportNewsShowMoveStatus.Conflict,
            ConflictReportIds: [conflictId]));
        await sut.Handle(_ctx.Object, Command(), CancellationToken.None);
        MoveReturns(new NewsReportNewsShowMoveResult(NewsReportNewsShowMoveStatus.Conflict) { Retryable = true });
        await sut.Handle(_ctx.Object, Command(), CancellationToken.None);
        MoveReturns(new NewsReportNewsShowMoveResult(NewsReportNewsShowMoveStatus.NotFound));
        await sut.Handle(_ctx.Object, Command(), CancellationToken.None);
        MoveReturns(new NewsReportNewsShowMoveResult(NewsReportNewsShowMoveStatus.BadRequest,
            Error: _fixture.Create<string>()));
        await sut.Handle(_ctx.Object, Command(), CancellationToken.None);
        MoveReturns(new NewsReportNewsShowMoveResult(NewsReportNewsShowMoveStatus.Failed));
        await sut.Handle(_ctx.Object, Command(), CancellationToken.None);

        // Assert
        _ctx.Verify(x => x.Conflict(
            It.Is<NewsReportNewsShowMoveResponse>(r => r.Retryable == null && r.ConflictReportIds.SingleOrDefault() == conflictId),
            It.IsAny<CancellationToken>()), Times.Once);
        _ctx.Verify(x => x.Conflict(
            It.Is<NewsReportNewsShowMoveResponse>(r => r.Retryable == true),
            It.IsAny<CancellationToken>()), Times.Once);
        _ctx.Verify(x => x.NotFound(It.IsAny<NewsReportNewsShowMoveResponse>(), It.IsAny<CancellationToken>()),
            Times.Once);
        _ctx.Verify(x => x.BadRequest(It.IsAny<ApiErrorResponse>(), It.IsAny<CancellationToken>()), Times.Once);
        _ctx.Verify(x => x.InternalError(
            It.IsAny<NewsReportNewsShowMoveResponse>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact(DisplayName =
        "The clear-show DTO mapping produces a command with TargetNewsShowId = null and passes it through " +
        "PostNewsReportNewsShowMoveHandler to MoveAsync (#1644).")]
    public async Task clear_show_dto_and_handler_forward_null_target_show_id()
    {
        // Arrange
        var reportId = _fixture.CreateGuid();
        var request = new NewsReportNewsShowMoveRequest { ReportIds = [reportId] };
        NewsReportNewsShowMoveCommand? captured = null;
        _mocker.GetMock<INewsReportNewsShowMoveService>()
            .Setup(s => s.MoveAsync(It.IsAny<NewsReportNewsShowMoveCommand>(), It.IsAny<CancellationToken>()))
            .Callback<NewsReportNewsShowMoveCommand, CancellationToken>((cmd, _) => captured = cmd)
            .ReturnsAsync(new NewsReportNewsShowMoveResult(
                NewsReportNewsShowMoveStatus.Accepted, MovedReportIds: [reportId]));
        var sut = _mocker.CreateInstance<PostNewsReportNewsShowMoveHandler>();

        // Act
        var command = request.ToClearCommand();
        await sut.Handle(_ctx.Object, command, CancellationToken.None);

        // Assert
        captured.Should().NotBeNull();
        captured!.TargetNewsShowId.Should().BeNull();
        captured.ReportIds.Should().Equal(reportId);
        _ctx.Verify(x => x.Accepted(
            It.Is<NewsReportNewsShowMoveResponse>(r =>
                r.TargetNewsShowId == null && r.MovedReportIds.Single() == reportId),
            It.IsAny<CancellationToken>()), Times.Once);
    }
}
