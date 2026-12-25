using Api.Models;
using Api.Services.Discovery;
using AutoFixture;
using FluentAssertions;
using Moq;
using Moq.AutoMock;
using RedditPodcastPoster.Models.Discovery;
using RedditPodcastPoster.PodcastServices.Abstractions.Models;
using RedditPodcastPoster.UrlSubmission.Models;
using RedditPodcastPoster.UrlSubmission.Submitters;
using Xunit;

namespace FunctionHost.Tests.Api.Services.Discovery;

public class DiscoveryNothingAddedRules
{
    private readonly Fixture _fixture = new();
    private readonly AutoMocker _mocker = new();

    [Theory(DisplayName =
        "A kept discovery result from which nothing could be added (no link, or links with different owners) is " +
        "reported as an error that says so and why, and is stamped as errored, never as accepted or created (#2126).")]
    [InlineData(DiscoverySubmitResultState.NoUrls, "no Spotify, Apple or YouTube link")]
    [InlineData(DiscoverySubmitResultState.DifferentPodcasts, "belong to different")]
    public async Task nothing_added_is_an_error_with_the_reason(DiscoverySubmitResultState state, string reason)
    {
        // Arrange
        var kept = new DiscoveryResult { Id = _fixture.Create<Guid>() };
        var documentId = _fixture.Create<Guid>();
        _mocker.GetMock<IDiscoveryResultsService>()
            .Setup(s => s.TryClaimForProcessing(It.IsAny<Guid[]>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([]);
        _mocker.GetMock<IDiscoveryResultsService>()
            .Setup(s => s.GetDiscoveryResult(It.IsAny<DiscoverySubmitRequest>()))
            .ReturnsAsync([kept]);
        _mocker.GetMock<IDiscoveryUrlSubmitter>()
            .Setup(s => s.Submit(It.IsAny<DiscoveryResult>(), It.IsAny<IndexingContext>(), It.IsAny<SubmitOptions>()))
            .ReturnsAsync(new DiscoverySubmitResult(state));
        var sut = _mocker.CreateDiscoveryCurationSubmitService();

        // Act
        var result = await sut.ApplyHeldAsync(
            new DiscoverySubmitRequest { DiscoveryResultsDocumentIds = [documentId], ResultIds = [kept.Id] },
            CancellationToken.None);
        var submitted = await sut.SubmitAsync(
            new DiscoverySubmitRequest { DiscoveryResultsDocumentIds = [documentId], ResultIds = [kept.Id] },
            CancellationToken.None);

        // Assert
        var outcome = submitted.Outcome!.Results.Should().ContainSingle().Which;
        outcome.Message.Should().Be(DiscoverySubmitItemOutcomeMessages.Error);
        outcome.Error.Should().StartWith("Not added:").And.Contain(reason);
        submitted.Outcome.ErrorsOccurred.Should().BeTrue();
        _mocker.GetMock<IDiscoveryResultsService>().Verify(s => s.MarkAsProcessed(
            It.IsAny<Guid[]>(),
            It.Is<Guid[]>(x => x.Length == 0),
            It.Is<Guid[]>(x => x.SequenceEqual(new[] { kept.Id })),
            It.IsAny<IReadOnlyList<DiscoverySubmitItemOutcome>>()));
    }
}
