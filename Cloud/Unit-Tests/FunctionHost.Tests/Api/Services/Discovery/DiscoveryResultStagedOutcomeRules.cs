using System.Text.Json;
using System.Text.Json.Nodes;
using FluentAssertions;
using Moq;
using Moq.AutoMock;
using Api.Dtos.Extensions;
using Api.Models;
using Api.Services.Discovery;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.Models.Discovery;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using RedditPodcastPoster.Persistence.Providers;
using Xunit;

namespace FunctionHost.Tests.Api.Services.Discovery;

/// <summary>S9 (#1686): a discovery result that was staged keeps its staged submission id so the UI can resume it.</summary>
public class DiscoveryResultStagedOutcomeRules
{
    private readonly DomainTestFixture _fixture = new();
    private readonly AutoMocker _mocker = new();
    private readonly JsonSerializerOptions _options = new JsonSerializerOptionsProvider().GetJsonSerializerOptions();

    private (DiscoveryResultsDocument Document, DiscoveryResult Result) ProcessedDocument()
    {
        var result = new DiscoveryResult { Id = _fixture.CreateGuid(), State = DiscoveryResultState.Unprocessed };
        var document = new DiscoveryResultsDocument(DateTime.UtcNow, [result])
        {
            SearchSince = "1d",
            State = DiscoveryResultsDocumentState.Processed
        };
        _mocker.GetMock<IDiscoveryResultsRepository>().Setup(r => r.GetById(document.Id)).ReturnsAsync(document);
        _mocker.GetMock<IDiscoveryResultsRepository>().Setup(r => r.Save(document)).Returns(Task.CompletedTask);
        _mocker.GetMock<IDiscoveryResultsRepository>()
            .Setup(r => r.GetByIds(It.IsAny<IEnumerable<Guid>>()))
            .Returns(() => AsyncOf(document));
        return (document, result);
    }

    private static async IAsyncEnumerable<T> AsyncOf<T>(T item)
    {
        yield return item;
        await Task.CompletedTask;
    }

    [Fact(DisplayName =
        "A staged discovery item is stamped Accepted with its staged submission id, and the submit-outcome read returns that id, so the UI can link to Resume.")]
    public async Task staged_outcome_is_stamped_and_read_back()
    {
        // Arrange
        var (document, result) = ProcessedDocument();
        var stagedId = _fixture.CreateGuid();
        var outcome = new DiscoverySubmitItemOutcome(result.Id, null, null,
            DiscoverySubmitItemOutcomeMessages.Staged, StagedSubmissionId: stagedId);
        var sut = _mocker.CreateInstance<DiscoveryResultsService>();

        // Act
        await sut.UpdateResultStates([document.Id], [result.Id], [], [outcome]);
        var read = await sut.GetSubmitOutcome([document.Id], [result.Id]);

        // Assert
        result.State.Should().Be(DiscoveryResultState.Accepted);
        result.AcceptedStagedSubmissionId.Should().Be(stagedId);
        read.Should().ContainSingle().Which.StagedSubmissionId.Should().Be(stagedId);
        read[0].ToDto().StagedSubmissionId.Should().Be(stagedId);
    }

    [Fact(DisplayName =
        "A discovery item that errors after being stamped staged clears the staged id, because an errored item has no staged submission to resume.")]
    public async Task error_restamp_clears_the_staged_id()
    {
        // Arrange
        var (document, result) = ProcessedDocument();
        result.AcceptedStagedSubmissionId = _fixture.CreateGuid();
        var outcome = new DiscoverySubmitItemOutcome(result.Id, null, null,
            DiscoverySubmitItemOutcomeMessages.Error, "boom");
        var sut = _mocker.CreateInstance<DiscoveryResultsService>();

        // Act
        await sut.UpdateResultStates([document.Id], [], [result.Id], [outcome]);

        // Assert
        result.State.Should().Be(DiscoveryResultState.AcceptError);
        result.AcceptedStagedSubmissionId.Should().BeNull();
    }

    [Fact(DisplayName =
        "A discovery result writes acceptedStagedSubmissionId only when it was staged, so ingested results serialise exactly as before.")]
    public void staged_id_is_omitted_when_not_staged()
    {
        // Arrange
        var ingested = new DiscoveryResult { Id = _fixture.CreateGuid() };
        var staged = new DiscoveryResult { Id = _fixture.CreateGuid(), AcceptedStagedSubmissionId = _fixture.CreateGuid() };

        // Act
        var ingestedJson = JsonSerializer.SerializeToNode(ingested, _options)!.AsObject();
        var stagedJson = JsonSerializer.SerializeToNode(staged, _options)!.AsObject();

        // Assert
        ingestedJson.ContainsKey("acceptedStagedSubmissionId").Should().BeFalse();
        stagedJson["acceptedStagedSubmissionId"]!.GetValue<Guid>().Should().Be(staged.AcceptedStagedSubmissionId!.Value);
    }
}
