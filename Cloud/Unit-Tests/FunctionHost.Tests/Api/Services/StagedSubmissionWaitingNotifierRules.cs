using Api.Services;
using Microsoft.Extensions.Options;
using Moq;
using Moq.AutoMock;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.Models.StagedSubmissions;
using RedditPodcastPoster.PushSubscriptions.Configuration;
using RedditPodcastPoster.PushSubscriptions.Publishers;
using Xunit;

namespace FunctionHost.Tests.Api.Services;

public class StagedSubmissionWaitingNotifierRules
{
    private readonly DomainTestFixture _fixture = new();
    private readonly AutoMocker _mocker = new();

    [Theory(DisplayName =
        "A new pending submission from a submitter or supervised curator sends one push; a full curator's own sends none (#2331).")]
    [InlineData("submit", 1)]
    [InlineData("curate:supervised", 1)]
    [InlineData("curate", 0)]
    public async Task push_is_for_others_work(string permission, int pushes)
    {
        // Arrange
        var sut = Sut(enabled: true);

        // Act
        await sut.NewItem(Item(permission));

        // Assert
        _mocker.GetMock<INotificationPublisher>()
            .Verify(x => x.SendPendingSubmissionNotification(), Times.Exactly(pushes));
    }

    [Fact(DisplayName = "With the switch off, a new pending submission sends no push (#2331).")]
    public async Task switch_off_sends_nothing()
    {
        // Arrange
        var sut = Sut(enabled: false);

        // Act
        await sut.NewItem(Item("submit"));

        // Assert
        _mocker.GetMock<INotificationPublisher>()
            .Verify(x => x.SendPendingSubmissionNotification(), Times.Never);
    }

    private StagedSubmissionWaitingNotifier Sut(bool enabled)
    {
        _mocker.Use(Options.Create(new DiscoveryReviewNotificationsOptions { PendingSubmissionsEnabled = enabled }));
        return _mocker.CreateInstance<StagedSubmissionWaitingNotifier>();
    }

    private StagedSubmission Item(string permission) => new()
    {
        Id = _fixture.CreateGuid(),
        State = StagedSubmissionState.Staged,
        SubmittedUrl = new Uri($"https://open.spotify.com/episode/{_fixture.CreateYouTubeId()}"),
        Submitter = new StagedSubmissionSubmitter { Subject = _fixture.CreateTitle(), Permission = permission }
    };
}
