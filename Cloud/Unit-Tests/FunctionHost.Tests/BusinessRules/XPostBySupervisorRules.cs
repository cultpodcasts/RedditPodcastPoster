using System.Net;
using Api.Handlers;
using Api.Handlers.Episodes;
using Api.Models;
using Api.Services.Episodes;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Moq.AutoMock;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using Xunit;

namespace FunctionHost.Tests.BusinessRules;

/// <summary>
/// #2321: a post to X costs money, so publishing with the Tweet flag is for a supervisor or admin. The one handler
/// serves every publish route (episode, film, news report, TV show episode).
/// </summary>
public class XPostBySupervisorRules
{
    private readonly DomainTestFixture _fixture = new();
    private readonly AutoMocker _mocker = new();

    public XPostBySupervisorRules()
    {
        _mocker.Use(NullLogger<PublishEpisodeHandler>.Instance);
        _mocker.GetMock<IEpisodePublishService>()
            .Setup(x => x.PublishAsync(It.IsAny<EpisodePublishRequestWrapper>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new EpisodePublishResult(EpisodePublishStatus.NotFound));
    }

    private async Task<(bool Published, HttpStatusCode? Refusal)> Publish(EpisodePublishRequest request,
        params string[] scopes)
    {
        var ctx = _mocker.GetMock<IHandlerContext>();
        ctx.Setup(x => x.HasScope(It.IsAny<string>())).Returns<string>(scope => scopes.Contains(scope));
        HttpStatusCode? refusal = null;
        ctx.Setup(x => x.Json(It.IsAny<HttpStatusCode>(), It.IsAny<object>(), It.IsAny<CancellationToken>()))
            .Callback<HttpStatusCode, object, CancellationToken>((status, _, _) => refusal = status);

        await _mocker.CreateInstance<PublishEpisodeHandler>().Handle(
            ctx.Object,
            new EpisodePublishRequestWrapper(_fixture.CreateGuid(), _fixture.CreateGuid(), request),
            CancellationToken.None);

        var published = _mocker.GetMock<IEpisodePublishService>().Invocations.Count > 0;
        return (published, refusal);
    }

    [Theory(DisplayName =
        "When a caller who is not a supervisor or admin publishes with the Tweet flag, then the whole request is refused with 403 and nothing is published; a supervised curator is refused even holding supervise or admin.")]
    [InlineData("curate")]
    [InlineData("curate", "submit")]
    [InlineData("curate", "curate:supervised", "supervise")]
    [InlineData("curate", "curate:supervised", "admin")]
    public async Task curator_cannot_post_to_x(params string[] scopes)
    {
        // Arrange
        var request = new EpisodePublishRequest { Tweet = true, BlueskyPost = true };

        // Act
        var (published, refusal) = await Publish(request, scopes);

        // Assert
        published.Should().BeFalse();
        refusal.Should().Be(HttpStatusCode.Forbidden);
    }

    [Theory(DisplayName =
        "When a supervisor or admin publishes with the Tweet flag, then the publish goes ahead.")]
    [InlineData("curate", "supervise")]
    [InlineData("curate", "admin")]
    public async Task supervisor_or_admin_can_post_to_x(params string[] scopes)
    {
        // Arrange
        var request = new EpisodePublishRequest { Tweet = true };

        // Act
        var (published, refusal) = await Publish(request, scopes);

        // Assert
        published.Should().BeTrue();
        refusal.Should().BeNull();
    }

    [Fact(DisplayName =
        "When a curator publishes without the Tweet flag, for example to Bluesky only, then the publish goes ahead, because only X is limited to supervisors and admins.")]
    public async Task curator_can_publish_without_x()
    {
        // Arrange
        var request = new EpisodePublishRequest { BlueskyPost = true };

        // Act
        var (published, refusal) = await Publish(request, "curate");

        // Assert
        published.Should().BeTrue();
        refusal.Should().BeNull();
    }
}
