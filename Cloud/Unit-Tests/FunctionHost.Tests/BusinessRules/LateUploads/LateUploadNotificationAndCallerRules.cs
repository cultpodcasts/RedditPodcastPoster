using Api.Handlers;
using Api.Handlers.LateUploads;
using Api.Models;
using Api.Services.Discovery;
using Api.Services.LateUploads;
using AutoFixture;
using FluentAssertions;
using Moq;
using Moq.AutoMock;
using RedditPodcastPoster.PushSubscriptions.Builders;
using RedditPodcastPoster.PushSubscriptions.Models;
using Xunit;

namespace FunctionHost.Tests.BusinessRules.LateUploads;

/// <summary>#2308: the push that opens the held uploads page, and who a decide request is treated as.</summary>
public class LateUploadNotificationAndCallerRules
{
    private readonly Fixture _fixture = new();
    private readonly AutoMocker _mocker = new();

    [Fact(DisplayName = "Both late-upload pushes open the late uploads page, under their own tags.")]
    public void pushes_open_the_page()
    {
        // Arrange
        var at = DateTimeOffset.UtcNow;

        // Act
        var held = LateUploadPayloadBuilder.Build(new LateUploadsHeldNotification(2), at).Notification!;
        var approval = LateUploadPayloadBuilder.Build(
            new LateUploadApprovalNotification(_fixture.Create<string>(), _fixture.Create<string>()), at).Notification!;

        // Assert
        held.Body.Should().Be("2 late uploads waiting for a decision.");
        held.Data!.OnActionClick!["default"].Url!.ToString().Should().Be("/late-uploads");
        approval.Data!.OnActionClick!["default"].Url!.ToString().Should().Be("/late-uploads");
        new[] { held.Tag, approval.Tag }.Should().Equal("late-upload", "late-upload-approval");
    }

    [Fact(DisplayName =
        "A supervised curator's decide request is treated as supervised and never as a supervisor, whatever else the token holds.")]
    public async Task supervised_takes_precedence()
    {
        // Arrange
        LateUploadCaller? seen = null;
        var ctx = _mocker.GetMock<IHandlerContext>();
        ctx.Setup(x => x.Subject).Returns(_fixture.Create<string>());
        ctx.Setup(x => x.HasScope(It.IsAny<string>())).Returns(true);
        ctx.Setup(x => x.ClaimValues(DiscoveryPermissions.SupervisorsClaim)).Returns([]);

        _mocker.GetMock<ILateUploadService>()
            .Setup(x => x.DecideAsync(
                It.IsAny<LateUploadDecideRoute>(), It.IsAny<LateUploadCaller>(), It.IsAny<CancellationToken>()))
            .Callback((LateUploadDecideRoute _, LateUploadCaller caller, CancellationToken _) => seen = caller)
            .ReturnsAsync(new LateUploadCommandResult(LateUploadCommandStatus.Accepted));

        // Act
        await _mocker.CreateInstance<PostLateUploadDecideHandler>().Handle(
            ctx.Object,
            new LateUploadDecideRoute(_fixture.Create<Guid>(), null, null),
            CancellationToken.None);

        // Assert
        seen!.Supervised.Should().BeTrue();
        seen.Review.IsAdmin.Should().BeFalse();
        seen.Review.IsSupervisor.Should().BeFalse();
    }
}
