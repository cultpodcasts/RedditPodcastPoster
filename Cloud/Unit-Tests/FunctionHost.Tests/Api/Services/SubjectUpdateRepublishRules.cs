using System.Linq.Expressions;
using Api.Models;
using Api.Services.Subjects;
using AutoFixture;
using FluentAssertions;
using Moq;
using Moq.AutoMock;
using RedditPodcastPoster.ContentPublisher.Publishers;
using RedditPodcastPoster.Models.Subjects;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using Xunit;
using SubjectEntity = RedditPodcastPoster.Models.Subjects.Subject;

namespace FunctionHost.Tests.Api.Services;

public class SubjectUpdateRepublishRules
{
    private readonly Fixture _fixture = new();
    private readonly AutoMocker _mocker = new();
    private readonly SubjectEntity _existing;

    public SubjectUpdateRepublishRules()
    {
        _existing = new SubjectEntity(_fixture.Create<string>());
        _mocker.Use(_mocker.CreateInstance<SubjectChangeApplier>());
        _mocker.GetMock<ISubjectRepository>()
            .Setup(x => x.GetBy(It.IsAny<Expression<Func<SubjectEntity, bool>>>()))
            .ReturnsAsync(() => _existing);
    }

    private Task<SubjectUpdateResult> Update(SubjectChangeRequest change) =>
        _mocker.CreateInstance<SubjectUpdateService>()
            .UpdateAsync(new SubjectChangeRequestWrapper(_existing.Id, change), CancellationToken.None);

    [Theory(DisplayName =
        "Plain English rule: when an update names aliases or the subject type, then the subject list is republished, because the published list carries them.")]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task republishes_for_published_fields(bool aliases, bool type)
    {
        // Arrange
        var change = new SubjectChangeRequest
        {
            Aliases = aliases ? [_fixture.Create<string>()] : null,
            SubjectType = type ? SubjectType.Meta : null
        };

        // Act
        await Update(change);

        // Assert
        _mocker.GetMock<ISubjectsPublisher>().Verify(x => x.PublishSubjects(), Times.Once);
    }

    [Fact(DisplayName =
        "Plain English rule: when an update names no published field, then the subject list is not republished, because it would not change.")]
    public async Task does_not_republish_for_other_fields()
    {
        // Arrange
        var change = new SubjectChangeRequest { RedditFlareText = _fixture.Create<string>() };

        // Act
        await Update(change);

        // Assert
        _mocker.GetMock<ISubjectsPublisher>().Verify(x => x.PublishSubjects(), Times.Never);
    }

    [Fact(DisplayName =
        "Plain English rule: when an update names associated subjects alone, then the subject list is not republished, because the published list does not carry them.")]
    public async Task does_not_republish_for_associated_subjects()
    {
        // Arrange
        var change = new SubjectChangeRequest { AssociatedSubjects = [_fixture.Create<string>()] };

        // Act
        await Update(change);

        // Assert
        _mocker.GetMock<ISubjectsPublisher>().Verify(x => x.PublishSubjects(), Times.Never);
    }

    [Fact(DisplayName =
        "Plain English rule: when republishing the subject list fails after the subject is saved, then the update is still accepted, because the change is stored.")]
    public async Task publish_failure_does_not_fail_the_update()
    {
        // Arrange
        _mocker.GetMock<ISubjectsPublisher>()
            .Setup(x => x.PublishSubjects())
            .ThrowsAsync(new InvalidOperationException());

        // Act
        var result = await Update(new SubjectChangeRequest { Aliases = [_fixture.Create<string>()] });

        // Assert
        result.Status.Should().Be(SubjectUpdateStatus.Accepted);
    }
}
