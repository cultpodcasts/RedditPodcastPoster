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
    private readonly List<DiscoveryResultsDocument> _written = [];
    private DiscoveryResultsDocument _stored = null!;
    private string _storedETag = "";
    private Action _afterNextRead = () => { };

    public DiscoveryReportUpdateRules()
    {
        var response = _mocker.GetMock<ItemResponse<DiscoveryResultsDocument>>();
        var container = _mocker.GetMock<Container>();
        container.Setup(c => c.ReadItemAsync<DiscoveryResultsDocument>(It.IsAny<string>(), It.IsAny<PartitionKey>(),
                It.IsAny<ItemRequestOptions>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() =>
            {
                response.SetupGet(r => r.Resource).Returns(_stored);
                response.SetupGet(r => r.ETag).Returns(_storedETag);
                var concurrentWrite = _afterNextRead;
                _afterNextRead = () => { };
                concurrentWrite();
                return response.Object;
            });
        // As Cosmos does: a replace with a stale IfMatchEtag is refused, one with no IfMatchEtag overwrites.
        container.Setup(c => c.ReplaceItemAsync(It.IsAny<DiscoveryResultsDocument>(), It.IsAny<string>(),
                It.IsAny<PartitionKey?>(), It.IsAny<ItemRequestOptions>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((DiscoveryResultsDocument document, string _, PartitionKey? _, ItemRequestOptions? options,
                CancellationToken _) =>
            {
                if (options?.IfMatchEtag is { } expected && expected != _storedETag)
                {
                    throw new CosmosException(_fixture.Create<string>(), HttpStatusCode.PreconditionFailed, 0,
                        _fixture.Create<string>(), 0);
                }

                _written.Add(document);
                return response.Object;
            });
    }

    [Fact(DisplayName =
        "When a report changes while it is being updated, the stale write is refused and the change is applied again to the newly stored report, so a state moved meanwhile is kept.")]
    public async Task concurrent_change_is_reapplied_to_the_stored_report()
    {
        // Arrange
        var held = Document(DiscoveryResultsDocumentState.PendingSupervisor);
        Store(held);
        _afterNextRead = () => Store(Document(DiscoveryResultsDocumentState.Processed));
        var sut = _mocker.CreateInstance<DiscoveryResultsRepository>();

        // Act
        var updated = await sut.TryUpdate(held.Id, document => document.ExcludeSpotify = true);

        // Assert
        updated.Should().BeTrue();
        var written = _written.Should().ContainSingle().Subject;
        written.State.Should().Be(DiscoveryResultsDocumentState.Processed);
        written.ExcludeSpotify.Should().BeTrue();
    }

    private void Store(DiscoveryResultsDocument document)
    {
        _stored = document;
        _storedETag = _fixture.Create<string>();
    }
    private DiscoveryResultsDocument Document(DiscoveryResultsDocumentState state) =>
        new(DateTime.UtcNow, []) { SearchSince = _fixture.Create<string>(), State = state };
}
