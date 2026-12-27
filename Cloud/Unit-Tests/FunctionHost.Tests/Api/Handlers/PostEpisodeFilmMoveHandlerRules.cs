using Api.Dtos;
using Api.Handlers;
using Api.Handlers.Episodes;
using Api.Models;
using Api.Services.Episodes;
using Moq;
using Moq.AutoMock;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using Xunit;
using EpisodeFilmMoveRequest = Api.Models.EpisodeFilmMoveRequest;

namespace FunctionHost.Tests.Api.Handlers;

/// <summary>#1791: the Move to film handler reports a redirect-refused create as the 409 move DTO.</summary>
public class PostEpisodeFilmMoveHandlerRules
{
    private readonly DomainTestFixture _fixture = new();
    private readonly AutoMocker _mocker = new();
    private readonly Mock<IHandlerContext> _ctx;

    public PostEpisodeFilmMoveHandlerRules()
    {
        _ctx = _mocker.GetMock<IHandlerContext>();
        _ctx.Setup(c => c.Conflict(It.IsAny<object>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((object _, CancellationToken _) => null!);
    }

    [Fact(DisplayName =
        "PostEpisodeFilmMoveHandler: a redirect-refused move responds 409 with the film-move DTO carrying the message, redirectKey and redirectTarget, and a store-unreadable refusal responds 409 with retryable true (#1791).")]
    public async Task redirect_refusals_respond_409_with_redirect_details_and_retryable_flag()
    {
        // Arrange
        var key = _fixture.Create<string>();
        var target = _fixture.Create<string>();
        var message = _fixture.Create<string>();
        _mocker.GetMock<IEpisodeFilmMoveService>()
            .SetupSequence(s => s.MoveAsync(It.IsAny<EpisodeFilmMoveCommand>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new EpisodeFilmMoveResult(EpisodeFilmMoveStatus.Conflict, Error: message)
            {
                RedirectKey = key,
                RedirectTarget = target
            })
            .ReturnsAsync(new EpisodeFilmMoveResult(EpisodeFilmMoveStatus.Conflict, Error: message)
            {
                Retryable = true
            });
        var sut = _mocker.CreateInstance<PostEpisodeFilmMoveHandler>();
        var command = new EpisodeFilmMoveCommand(
            _fixture.CreateGuid(), _fixture.CreateGuid(), new EpisodeFilmMoveRequest());

        // Act
        await sut.Handle(_ctx.Object, command, CancellationToken.None);
        await sut.Handle(_ctx.Object, command, CancellationToken.None);

        // Assert
        _ctx.Verify(x => x.Conflict(
            It.Is<EpisodeFilmMoveResponse>(r =>
                r.Error == message && r.RedirectKey == key && r.RedirectTarget == target && r.Retryable == null),
            It.IsAny<CancellationToken>()), Times.Once);
        _ctx.Verify(x => x.Conflict(
            It.Is<EpisodeFilmMoveResponse>(r =>
                r.Error == message && r.Retryable == true && r.RedirectKey == null),
            It.IsAny<CancellationToken>()), Times.Once);
    }
}
