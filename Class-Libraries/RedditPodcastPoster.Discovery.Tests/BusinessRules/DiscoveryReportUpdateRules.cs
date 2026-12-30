using System.Net;
using AutoFixture;
using FluentAssertions;
using Microsoft.Azure.Cosmos;
using Moq;
using Moq.AutoMock;
using RedditPodcastPoster.Discovery.Repositories;
using RedditPodcastPoster.Models.Discovery;
using Xunit;

namespace RedditPodcastPoster.Discovery.Tests.BusinessRules;

public class DiscoveryReportUpdateRules
{
    private readonly Fixture _fixture = new();
    private readonly AutoMocker _mocker = new();
    private readonly List<DiscoveryResultsDocument> _reads = [];
    private readonly List<DiscoveryResultsDocument> _written = [];
    private int _conflicts;

    public DiscoveryReportUpdateRules()
    {
        var response = _mocker.GetMock<ItemResponse<DiscoveryResultsDocument>>();
        response.SetupGet(r => r.ETag).Returns(_fixture.Create<string>());
        var container = _mocker.GetMock<Container>();
        container.Setup(c => c.ReadItemAsync<DiscoveryResultsDocument>(It.IsAny<string>(), It.IsAny<PartitionKey>(),
                It.IsAny<ItemRequestOptions>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() =>
            {
                var stored = _reads[0];
                _reads.RemoveAt(0);
                response.SetupGet(r => r.Resource).Returns(stored);
                return response.Object;
            });
        container.Setup(c => c.ReplaceItemAsync(It.IsAny<DiscoveryResultsDocument>(), It.IsAny<string>(),
                It.IsAny<PartitionKey?>(), It.IsAny<ItemRequestOptions>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((DiscoveryResultsDocument document, string _, PartitionKey? _, ItemRequestOptions _,
                CancellationToken _) =>
            {
                if (_conflicts-- > 0)
                {
                    throw new CosmosException(_fixture.Create<string>(), HttpStatusCode.PreconditionFailed, 0,
                        _fixture.Create<string>(), 0);
                }

                _written.Add(document);
                return response.Object;
            });
    }

    [Fact(DisplayName =
        "When a report changes while it is being updated, the change is applied again to the newly stored report, so a state moved meanwhile is kept.")]
    public async Task concurrent_change_is_reapplied_to_the_stored_report()
    {
        // Arrange
        var held = Document(DiscoveryResultsDocumentState.PendingSupervisor);
        var processed = Document(DiscoveryResultsDocumentState.Processed);
        _reads.AddRange([held, processed]);
        _conflicts = 1;
        var sut = _mocker.CreateInstance<DiscoveryResultsRepository>();

        // Act
        var updated = await sut.TryUpdate(held.Id, document => document.ExcludeSpotify = true);

        // Assert
        updated.Should().BeTrue();
        var written = _written.Should().ContainSingle().Subject;
        written.State.Should().Be(DiscoveryResultsDocumentState.Processed);
        written.ExcludeSpotify.Should().BeTrue();
    }

    private DiscoveryResultsDocument Document(DiscoveryResultsDocumentState state) =>
        new(DateTime.UtcNow, []) { SearchSince = _fixture.Create<string>(), State = state };
}
