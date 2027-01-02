using FluentAssertions;
using Moq;
using Moq.AutoMock;
using RedditPodcastPoster.ContentPublisher.Publishers;
using AutoFixture;
using RedditPodcastPoster.Models.StagedSubmissions;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;

namespace RedditPodcastPoster.ContentPublisher.Tests.BusinessRules;

public class PendingSubmissionBadgeRules
{
    private readonly Fixture _fixture = new();
    private readonly AutoMocker _mocker = new();

    [Fact(DisplayName = "a new staged submission republishes the pending badge data and is reported once (#2331)")]
    public async Task NewItemRepublishesAndReports()
    {
        // Arrange
        var item = Item();
        _mocker.GetMock<IStagedSubmissionRepository>()
            .Setup(x => x.Save(item))
            .Callback(() => item.CreatedAt = _fixture.Create<DateTime>())
            .Returns(Task.CompletedTask);
        var sut = _mocker.CreateInstance<BadgePublishingStagedSubmissionRepository>();

        // Act
        await sut.Save(item);
        await sut.Save(item);

        // Assert
        _mocker.GetMock<IDiscoveryBadgePublisher>().Verify(
            x => x.PublishPendingSubmissions(_mocker.Get<IStagedSubmissionRepository>()), Times.Exactly(2));
        _mocker.GetMock<IStagedSubmissionWaitingNotifier>().Verify(x => x.NewItem(item), Times.Once);
    }

    [Fact(DisplayName = "a replace that changed nothing does not republish the pending badge data (#2331)")]
    public async Task LostReplaceDoesNotRepublish()
    {
        // Arrange
        var sut = _mocker.CreateInstance<BadgePublishingStagedSubmissionRepository>();

        // Act
        var result = await sut.TryReplace(Item(), _fixture.Create<string>());

        // Assert
        result.Should().BeNull();
        _mocker.GetMock<IDiscoveryBadgePublisher>().Verify(
            x => x.PublishPendingSubmissions(It.IsAny<IStagedSubmissionRepository>()), Times.Never);
    }

    [Fact(DisplayName =
        "a replace that saved the item republishes the pending badge data, because commit and discard change the count (#2331)")]
    public async Task SavedReplaceRepublishes()
    {
        // Arrange
        var item = Item();
        var etag = _fixture.Create<string>();
        _mocker.GetMock<IStagedSubmissionRepository>()
            .Setup(x => x.TryReplace(item, etag, It.IsAny<CancellationToken>()))
            .ReturnsAsync(_fixture.Create<string>());
        var sut = _mocker.CreateInstance<BadgePublishingStagedSubmissionRepository>();

        // Act
        await sut.TryReplace(item, etag);

        // Assert
        _mocker.GetMock<IDiscoveryBadgePublisher>().Verify(
            x => x.PublishPendingSubmissions(_mocker.Get<IStagedSubmissionRepository>()), Times.Once);
    }

    private StagedSubmission Item() => new()
    {
        Id = _fixture.Create<Guid>(),
        SubmittedUrl = new Uri($"https://{_fixture.Create<Guid>():N}.example/episode"),
        NormalisedUrls = [],
        Submitter = new StagedSubmissionSubmitter { Subject = _fixture.Create<string>(), Permission = "submit" }
    };
}
