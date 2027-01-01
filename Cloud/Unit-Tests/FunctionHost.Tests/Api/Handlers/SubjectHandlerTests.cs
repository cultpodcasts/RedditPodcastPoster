using System.Linq.Expressions;
using AutoFixture;
using FluentAssertions;
using Moq;
using Moq.AutoMock;
using Api.Models;
using Api.Services.Subjects;
using RedditPodcastPoster.ContentPublisher.Publishers;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using RedditPodcastPoster.Subjects.Factories;
using RedditPodcastPoster.Subjects.Services;
using Xunit;
using SubjectEntity = RedditPodcastPoster.Models.Subjects.Subject;

namespace FunctionHost.Tests.Api.Handlers;

/// <summary>
/// Subject create/update persist flair fields to Cosmos without live Reddit sync (Reddit.NET retired).
/// </summary>
public class SubjectHandlerTests
{
    private readonly Fixture _fixture = new();
    private readonly AutoMocker _mocker = new();

    public SubjectHandlerTests()
    {
        _mocker.Use(_mocker.CreateInstance<SubjectChangeApplier>());
    }

    [Fact(DisplayName =
        "Plain English rule: when a subject is created with a Reddit flair template id, then save the subject and publish subjects without live Reddit flair sync, because Reddit.NET is retired.")]
    public async Task create_with_flair_id_saves_subject_without_live_reddit()
    {
        // Arrange
        var name = _fixture.Create<string>();
        var flairId = _fixture.Create<Guid>();
        var entity = new SubjectEntity(name);

        _mocker.GetMock<ISubjectFactory>().Setup(x => x.Create(name, null, null, null)).ReturnsAsync(entity);
        _mocker.GetMock<ISubjectService>()
            .Setup(x => x.Match(It.IsAny<SubjectEntity>()))
            .ReturnsAsync((SubjectEntity?)null);

        var service = _mocker.CreateInstance<SubjectCreateService>();

        // Act
        var result = await service.CreateAsync(
            new SubjectChangeRequest { Name = name, RedditFlairTemplateId = flairId },
            CancellationToken.None);

        // Assert
        result.Status.Should().Be(SubjectCreateStatus.Accepted);
        _mocker.GetMock<ISubjectRepository>().Verify(
            x => x.Save(It.Is<SubjectEntity>(s => s.RedditFlairTemplateId == flairId)),
            Times.Once);
        _mocker.GetMock<ISubjectsPublisher>().Verify(x => x.PublishSubjects(), Times.Once);
    }

    [Fact(DisplayName =
        "Plain English rule: when a subject is updated with a Reddit flair template id, then persist the flair id on the subject without live Reddit sync, because Reddit.NET is retired.")]
    public async Task update_with_flair_id_saves_subject_without_live_reddit()
    {
        // Arrange
        var flairId = _fixture.Create<Guid>();
        var existing = new SubjectEntity(_fixture.Create<string>());

        _mocker.GetMock<ISubjectRepository>()
            .Setup(x => x.GetBy(It.IsAny<Expression<Func<SubjectEntity, bool>>>()))
            .ReturnsAsync(existing);

        var service = _mocker.CreateInstance<SubjectUpdateService>();

        // Act
        var result = await service.UpdateAsync(
            new SubjectChangeRequestWrapper(existing.Id, new SubjectChangeRequest { RedditFlairTemplateId = flairId }),
            CancellationToken.None);

        // Assert
        result.Status.Should().Be(SubjectUpdateStatus.Accepted);
        existing.RedditFlairTemplateId.Should().Be(flairId);
        _mocker.GetMock<ISubjectRepository>().Verify(x => x.Save(existing), Times.Once);
    }
}
