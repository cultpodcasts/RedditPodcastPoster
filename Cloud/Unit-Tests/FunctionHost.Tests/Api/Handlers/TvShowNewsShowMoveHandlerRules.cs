using Api.Dtos;
using Api.Handlers;
using Api.Handlers.News;
using Api.Models;
using Api.Services.News;
using Moq;
using Moq.AutoMock;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using Xunit;

namespace FunctionHost.Tests.Api.Handlers;

/// <summary>#1644: status codes and bodies of the TV show → news show migration.</summary>
public class TvShowNewsShowMoveHandlerRules
{
    private readonly DomainTestFixture _fixture = new();
    private readonly AutoMocker _mocker = new();
    private readonly Mock<IHandlerContext> _ctx;

    public TvShowNewsShowMoveHandlerRules()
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

    private TvShowNewsShowMoveCommand Command() =>
        new(_fixture.CreateGuid(), _fixture.CreateGuid(), null);

    private void MoveReturns(TvShowNewsShowMoveResult result) =>
        _mocker.GetMock<ITvShowNewsShowMoveService>()
            .Setup(s => s.MoveAsync(It.IsAny<TvShowNewsShowMoveCommand>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(result);

    [Fact(DisplayName =
        "An accepted migration responds 202 with the new show and the migrated playable ids, so the caller can answer without a follow-up GET.")]
    public async Task accepted_migration_returns_202_with_the_outcome()
    {
        // Arrange
        var tvShowId = _fixture.CreateGuid();
        var newsShowId = _fixture.CreateGuid();
        var showName = _fixture.CreateTitle();
        var reportId = _fixture.CreateGuid();
        MoveReturns(new TvShowNewsShowMoveResult(
            TvShowNewsShowMoveStatus.Accepted, tvShowId, newsShowId, showName, [reportId]));
        var sut = _mocker.CreateInstance<PostTvShowNewsShowMoveHandler>();

        // Act
        await sut.Handle(_ctx.Object, Command(), CancellationToken.None);

        // Assert
        _ctx.Verify(x => x.Accepted(
            It.Is<TvShowNewsShowMoveResponse>(r =>
                r.TvShowId == tvShowId &&
                r.NewsShowId == newsShowId &&
                r.NewsShowName == showName &&
                r.MovedReportIds.Single() == reportId),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact(DisplayName =
        "A refused migration responds 409 or 404 with the error, an invalid one 400, and a failed one 500 with TV rows kept.")]
    public async Task refused_and_failed_migrations_map_to_their_status_codes()
    {
        // Arrange
        var sut = _mocker.CreateInstance<PostTvShowNewsShowMoveHandler>();

        // Act
        MoveReturns(new TvShowNewsShowMoveResult(TvShowNewsShowMoveStatus.Conflict,
            Error: _fixture.Create<string>()));
        await sut.Handle(_ctx.Object, Command(), CancellationToken.None);
        MoveReturns(new TvShowNewsShowMoveResult(TvShowNewsShowMoveStatus.NotFound,
            Error: _fixture.Create<string>()));
        await sut.Handle(_ctx.Object, Command(), CancellationToken.None);
        MoveReturns(new TvShowNewsShowMoveResult(TvShowNewsShowMoveStatus.BadRequest,
            Error: _fixture.Create<string>()));
        await sut.Handle(_ctx.Object, Command(), CancellationToken.None);
        MoveReturns(new TvShowNewsShowMoveResult(TvShowNewsShowMoveStatus.Failed,
            Error: _fixture.Create<string>()));
        await sut.Handle(_ctx.Object, Command(), CancellationToken.None);

        // Assert
        _ctx.Verify(x => x.Conflict(It.IsAny<TvShowNewsShowMoveResponse>(), It.IsAny<CancellationToken>()), Times.Once);
        _ctx.Verify(x => x.NotFound(It.IsAny<TvShowNewsShowMoveResponse>(), It.IsAny<CancellationToken>()), Times.Once);
        _ctx.Verify(x => x.BadRequest(It.IsAny<ApiErrorResponse>(), It.IsAny<CancellationToken>()), Times.Once);
        _ctx.Verify(x => x.InternalError(It.IsAny<TvShowNewsShowMoveResponse>(), It.IsAny<CancellationToken>()),
            Times.Once);
    }
}
