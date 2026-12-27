using Api.Dtos;
using Api.Handlers;
using Api.Handlers.Episodes;
using Api.Models;
using Api.Services.Episodes;
using Moq;
using Moq.AutoMock;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using Xunit;
using EpisodeTvShowMoveRequest = Api.Models.EpisodeTvShowMoveRequest;

namespace FunctionHost.Tests.Api.Handlers;

/// <summary>#1790: the Move to TV show handler reports a redirect-refused create as the 409 move DTO.</summary>
public class PostEpisodeTvShowMoveHandlerRules
{
    private readonly DomainTestFixture _fixture = new();
    private readonly AutoMocker _mocker = new();
    private readonly Mock<IHandlerContext> _ctx;

    public PostEpisodeTvShowMoveHandlerRules()
    {
        _ctx = _mocker.GetMock<IHandlerContext>();
        _ctx.Setup(c => c.Conflict(It.IsAny<object>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((object _, CancellationToken _) => null!);
    }

    [Fact(DisplayName =
        "PostEpisodeTvShowMoveHandler: a redirect-refused createShow responds 409 with the TV-move DTO carrying the message, redirectKey and redirectTarget, and a store-unreadable refusal responds 409 with retryable true (#1790).")]
    public async Task redirect_refusals_respond_409_with_redirect_details_and_retryable_flag()
    {
        // Arrange
        var key = _fixture.Create<string>();
        var target = _fixture.Create<string>();
        var message = _fixture.Create<string>();
        _mocker.GetMock<IEpisodeTvShowMoveService>()
            .SetupSequence(s => s.MoveAsync(It.IsAny<EpisodeTvShowMoveCommand>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new EpisodeTvShowMoveResult(EpisodeTvShowMoveStatus.Conflict, Error: message)
            {
                RedirectKey = key,
                RedirectTarget = target
            })
            .ReturnsAsync(new EpisodeTvShowMoveResult(EpisodeTvShowMoveStatus.Conflict, Error: message)
            {
                Retryable = true
            });
        var sut = _mocker.CreateInstance<PostEpisodeTvShowMoveHandler>();
        var command = new EpisodeTvShowMoveCommand(
            _fixture.CreateGuid(),
            _fixture.CreateGuid(),
            new EpisodeTvShowMoveRequest { TvShowName = _fixture.CreateTitle(), CreateShow = true });

        // Act
        await sut.Handle(_ctx.Object, command, CancellationToken.None);
        await sut.Handle(_ctx.Object, command, CancellationToken.None);

        // Assert
        _ctx.Verify(x => x.Conflict(
            It.Is<EpisodeTvShowMoveResponse>(r =>
                r.Error == message && r.RedirectKey == key && r.RedirectTarget == target && r.Retryable == null),
            It.IsAny<CancellationToken>()), Times.Once);
        _ctx.Verify(x => x.Conflict(
            It.Is<EpisodeTvShowMoveResponse>(r =>
                r.Error == message && r.Retryable == true && r.RedirectKey == null),
            It.IsAny<CancellationToken>()), Times.Once);
    }
}
