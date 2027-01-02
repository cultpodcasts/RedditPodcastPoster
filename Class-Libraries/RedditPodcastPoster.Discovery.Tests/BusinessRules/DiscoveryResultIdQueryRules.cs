using FluentAssertions;
using Microsoft.Azure.Cosmos;
using Moq;
using Moq.AutoMock;
using RedditPodcastPoster.Discovery.Repositories;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.Models.Discovery;

namespace RedditPodcastPoster.Discovery.Tests.BusinessRules;

public class DiscoveryResultIdQueryRules
{
    private readonly DomainTestFixture _fixture = new();
    private readonly AutoMocker _mocker = new();

    [Fact(DisplayName =
        "Reports are found by result id with one WHERE EXISTS query over the stored discoveryResults ids (#2333).")]
    public async Task result_ids_are_filtered_in_where_exists()
    {
        // Arrange
        var id = _fixture.CreateGuid();
        var queries = new List<QueryDefinition>();
        _mocker.GetMock<Container>()
            .Setup(c => c.GetItemQueryIterator<DiscoveryResultsDocument>(
                It.IsAny<QueryDefinition>(), It.IsAny<string>(), It.IsAny<QueryRequestOptions>()))
            .Callback((QueryDefinition q, string _, QueryRequestOptions _) => queries.Add(q))
            .Returns(Mock.Of<FeedIterator<DiscoveryResultsDocument>>());
        var sut = _mocker.CreateInstance<DiscoveryResultsRepository>();

        // Act
        await foreach (var _ in sut.GetByResultIds([id]))
        {
        }

        // Assert
        var query = queries.Should().ContainSingle().Subject;
        query.QueryText.Should().Be(
            "SELECT * FROM c WHERE c.type = @type AND EXISTS(SELECT VALUE r FROM r IN c.discoveryResults " +
            "WHERE ARRAY_CONTAINS(@ids, r.id))");
        var parameters = query.GetQueryParameters().ToDictionary(p => p.Name, p => p.Value);
        parameters["@type"].Should().Be("Discovery");
        parameters["@ids"].Should().BeEquivalentTo(new[] { id.ToString() });
    }
}
