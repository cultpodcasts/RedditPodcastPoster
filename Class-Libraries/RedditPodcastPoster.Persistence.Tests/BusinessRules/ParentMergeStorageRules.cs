using System.Net;
using System.Text.Json;
using FluentAssertions;
using Microsoft.Azure.Cosmos;
using Moq;
using Moq.AutoMock;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.Models.Catalogue;
using RedditPodcastPoster.Persistence.Repositories;
using Xunit;

namespace RedditPodcastPoster.Persistence.Tests.BusinessRules;

/// <summary>Storage for the parent merge (#1921): what is saved before a merge, and for how long.</summary>
public class ParentMergeStorageRules
{
    private readonly AutoMocker _mocker = new();
    private readonly DomainTestFixture _fixture = new();

    private ParentMergeBackup Row() => new()
    {
        Id = _fixture.CreateGuid(),
        MergeId = _fixture.CreateGuid(),
        TargetId = _fixture.CreateGuid(),
        SourceId = _fixture.CreateGuid(),
        Kind = ParentMergeBackupKind.Episode,
        Document = JsonSerializer.SerializeToElement(new {title = _fixture.CreateTitle()})
    };

    private static CosmosException Failure(HttpStatusCode status) => new(status.ToString(), status, 0, "", 0);

    [Fact(DisplayName = "A saved row is kept 90 days and filed under its merge.")]
    public async Task backup_is_kept_90_days()
    {
        // Arrange
        var row = Row();
        row.TimeToLiveSeconds = null;
        var sut = _mocker.CreateInstance<ParentMergeBackupStore>();

        // Act
        var created = await sut.TryCreate(row);

        // Assert
        created.Should().BeTrue();
        row.TimeToLiveSeconds.Should().Be((int)TimeSpan.FromDays(90).TotalSeconds);
        _mocker.GetMock<Container>().Verify(x => x.CreateItemAsync(
            row, new PartitionKey(row.MergeId.ToString()), null, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact(DisplayName =
        "A row already saved for a merge is never overwritten, so a resumed merge cannot replace what was there " +
        "before with what the merge has since written.")]
    public async Task saved_row_is_never_overwritten()
    {
        // Arrange
        _mocker.GetMock<Container>()
            .Setup(x => x.CreateItemAsync(
                It.IsAny<ParentMergeBackup>(), It.IsAny<PartitionKey?>(), null, It.IsAny<CancellationToken>()))
            .ThrowsAsync(Failure(HttpStatusCode.Conflict));
        var sut = _mocker.CreateInstance<ParentMergeBackupStore>();

        // Act
        var created = await sut.TryCreate(Row());

        // Assert
        created.Should().BeFalse();
        _mocker.GetMock<Container>().Invocations.Should()
            .OnlyContain(x => x.Method.Name == nameof(Container.CreateItemAsync));
    }

    [Fact(DisplayName = "A row that cannot be saved fails the capture, so the merge does not start.")]
    public async Task failed_save_is_not_swallowed()
    {
        // Arrange
        _mocker.GetMock<Container>()
            .Setup(x => x.CreateItemAsync(
                It.IsAny<ParentMergeBackup>(), It.IsAny<PartitionKey?>(), null, It.IsAny<CancellationToken>()))
            .ThrowsAsync(Failure(HttpStatusCode.RequestEntityTooLarge));
        var sut = _mocker.CreateInstance<ParentMergeBackupStore>();

        // Act
        var act = () => sut.TryCreate(Row());

        // Assert
        await act.Should().ThrowAsync<CosmosException>();
    }

    [Fact(DisplayName = "Recording what a merge did keeps the saved document as it was.")]
    public async Task outcome_keeps_the_document()
    {
        // Arrange
        var row = Row();
        var saved = row.Document!.Value.GetRawText();
        var response = _mocker.GetMock<ItemResponse<ParentMergeBackup>>();
        response.SetupGet(x => x.Resource).Returns(row);
        _mocker.GetMock<Container>()
            .Setup(x => x.ReadItemAsync<ParentMergeBackup>(
                row.Id.ToString(), It.IsAny<PartitionKey>(), null, It.IsAny<CancellationToken>()))
            .ReturnsAsync(response.Object);
        var outcome = new ParentMergeOutcome {Action = ParentMergeAction.Moved};
        var sut = _mocker.CreateInstance<ParentMergeBackupStore>();

        // Act
        await sut.RecordOutcome(row.MergeId, row.Id, outcome);

        // Assert
        row.Outcome.Should().BeSameAs(outcome);
        row.Document!.Value.GetRawText().Should().Be(saved);
        _mocker.GetMock<Container>().Verify(x => x.UpsertItemAsync(
            row, new PartitionKey(row.MergeId.ToString()), null, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact(DisplayName = "A row without the stored document is refused, because undo would have nothing to restore.")]
    public async Task row_without_document_is_refused()
    {
        // Arrange
        var row = Row();
        row.Document = null;
        var sut = _mocker.CreateInstance<ParentMergeBackupStore>();

        // Act
        var act = () => sut.TryCreate(row);

        // Assert
        await act.Should().ThrowAsync<ArgumentException>();
        _mocker.GetMock<Container>().Invocations.Should().BeEmpty();
    }

    [Fact(DisplayName = "A merge job is kept 7 days from its last write.")]
    public async Task job_is_kept_7_days()
    {
        // Arrange
        var job = new ParentMergeJob {Id = _fixture.CreateGuid(), TimeToLiveSeconds = null};
        var sut = _mocker.CreateInstance<ParentMergeJobStore>();

        // Act
        await sut.Save(job);

        // Assert
        job.TimeToLiveSeconds.Should().Be((int)TimeSpan.FromDays(7).TotalSeconds);
        _mocker.GetMock<Container>().Verify(x => x.UpsertItemAsync(
            job, new PartitionKey(job.Id.ToString()), null, It.IsAny<CancellationToken>()), Times.Once);
    }
}
