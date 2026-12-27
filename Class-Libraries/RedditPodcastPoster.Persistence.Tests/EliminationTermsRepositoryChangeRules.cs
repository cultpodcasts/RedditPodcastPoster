using FluentAssertions;
using Microsoft.Azure.Cosmos;
using Moq;
using Moq.AutoMock;
using RedditPodcastPoster.Models.Subjects;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using RedditPodcastPoster.Persistence.Repositories;

namespace RedditPodcastPoster.Persistence.Tests;

public class EliminationTermsRepositoryChangeRules
{
    [Fact(DisplayName =
        "When the elimination-terms document does not exist yet, then a change creates it with a null ETag, because the first term must not need a pre-seeded document.")]
    public async Task missing_document_is_created()
    {
        // Arrange
        var mocker = new AutoMocker();
        var lookups = mocker.GetMock<ILookupRepository>();
        lookups.Setup(l => l.GetEliminationTermsWithETag()).ReturnsAsync((null, null));
        lookups.Setup(l => l.TrySaveEliminationTerms(It.IsAny<EliminationTerms>(), null)).ReturnsAsync(true);
        var sut = mocker.CreateInstance<EliminationTermsRepository>();

        // Act
        var result = await sut.Change(_ => EliminationTermsChange.Replace(["alpha"]));

        // Assert
        result.Status.Should().Be(EliminationTermsChangeStatus.Committed);
        lookups.Verify(l => l.TrySaveEliminationTerms(
            It.Is<EliminationTerms>(t => t.Terms.SequenceEqual(new[] { "alpha" })), null), Times.Once);
    }

    [Fact(DisplayName =
        "When a write loses the ETag race, then the mutation is re-run on a fresh read, because a lost update would drop another curator's term.")]
    public async Task lost_race_reruns_the_mutation()
    {
        // Arrange
        var mocker = new AutoMocker();
        var lookups = mocker.GetMock<ILookupRepository>();
        var reads = 0;
        lookups.Setup(l => l.GetEliminationTermsWithETag()).ReturnsAsync(() =>
            (new EliminationTerms { Terms = reads++ == 0 ? [] : ["other"] }, $"etag{reads}"));
        lookups.Setup(l => l.TrySaveEliminationTerms(It.IsAny<EliminationTerms>(), "etag1")).ReturnsAsync(false);
        lookups.Setup(l => l.TrySaveEliminationTerms(It.IsAny<EliminationTerms>(), "etag2")).ReturnsAsync(true);
        var sut = mocker.CreateInstance<EliminationTermsRepository>();

        // Act
        var result = await sut.Change(stored => EliminationTermsChange.Replace(stored.Append("mine").ToList()));

        // Assert
        result.Status.Should().Be(EliminationTermsChangeStatus.Committed);
        lookups.Verify(l => l.TrySaveEliminationTerms(
            It.Is<EliminationTerms>(t => t.Terms.SequenceEqual(new[] { "other", "mine" })), "etag2"), Times.Once);
    }

    [Fact(DisplayName =
        "When every attempt loses the ETag race, then the change reports Conflict after the maximum attempts, because the caller must be told nothing was saved.")]
    public async Task exhausted_attempts_report_conflict()
    {
        // Arrange
        var mocker = new AutoMocker();
        var lookups = mocker.GetMock<ILookupRepository>();
        lookups.Setup(l => l.GetEliminationTermsWithETag()).ReturnsAsync((new EliminationTerms(), "etag"));
        lookups.Setup(l => l.TrySaveEliminationTerms(It.IsAny<EliminationTerms>(), It.IsAny<string?>()))
            .ReturnsAsync(false);
        var sut = mocker.CreateInstance<EliminationTermsRepository>();

        // Act
        var result = await sut.Change(_ => EliminationTermsChange.Replace(["x"]));

        // Assert
        result.Status.Should().Be(EliminationTermsChangeStatus.Conflict);
        lookups.Verify(l => l.GetEliminationTermsWithETag(), Times.Exactly(EliminationTermsRepository.MaxAttempts));
    }

    [Fact(DisplayName =
        "When the mutation reports no change or a rejection, then nothing is written, because idempotent commands must not touch the document.")]
    public async Task unchanged_and_rejected_do_not_write()
    {
        // Arrange
        var mocker = new AutoMocker();
        var lookups = mocker.GetMock<ILookupRepository>();
        lookups.Setup(l => l.GetEliminationTermsWithETag()).ReturnsAsync((new EliminationTerms(), "etag"));
        var sut = mocker.CreateInstance<EliminationTermsRepository>();

        // Act
        var unchanged = await sut.Change(_ => EliminationTermsChange.Unchanged);
        var rejected = await sut.Change(_ => EliminationTermsChange.Reject("no"));

        // Assert
        unchanged.Status.Should().Be(EliminationTermsChangeStatus.Unchanged);
        rejected.Status.Should().Be(EliminationTermsChangeStatus.Rejected);
        lookups.Verify(l => l.TrySaveEliminationTerms(It.IsAny<EliminationTerms>(), It.IsAny<string?>()), Times.Never);
    }

    [Fact(DisplayName =
        "When the document was deleted between the read and a replace (404), then the save reports a lost race instead of throwing, because the change re-reads and recreates it rather than answering 500.")]
    public async Task replace_of_a_deleted_document_is_a_lost_race()
    {
        // Arrange
        var mocker = new AutoMocker();
        mocker.GetMock<Container>()
            .Setup(c => c.ReplaceItemAsync(It.IsAny<EliminationTerms>(), It.IsAny<string>(), It.IsAny<PartitionKey?>(),
                It.IsAny<ItemRequestOptions>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new CosmosException("synthetic", System.Net.HttpStatusCode.NotFound, 0, string.Empty, 0));
        var sut = mocker.CreateInstance<LookupRepository>();

        // Act
        var saved = await sut.TrySaveEliminationTerms(new EliminationTerms(), "etag");

        // Assert
        saved.Should().BeFalse();
    }
}