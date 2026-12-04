using System.Net;
using FluentAssertions;
using Microsoft.Azure.Cosmos;
using Moq;
using Moq.AutoMock;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.Persistence.Repositories;

namespace RedditPodcastPoster.Persistence.Tests;

public class NewsReportRepositoryCountByNewsShowIdRules
{
    private readonly DomainTestFixture _fixture = new();
    private readonly AutoMocker _mocker = new();
    private readonly List<(QueryDefinition Query, QueryRequestOptions? Options)> _queries = [];
    private int _storedCount;

    public NewsReportRepositoryCountByNewsShowIdRules()
    {
        _mocker.GetMock<Container>()
            .Setup(c => c.GetItemQueryIterator<int>(
                It.IsAny<QueryDefinition>(), It.IsAny<string>(), It.IsAny<QueryRequestOptions>()))
            .Returns((QueryDefinition query, string? _, QueryRequestOptions? options) =>
            {
                _queries.Add((query, options));
                return CountIterator(_storedCount);
            });
    }

    [Fact(DisplayName =
        "Counting a news show's reports is one COUNT(1) query that filters on the organisation id and the show id " +
        "with parameters, because the publisher only needs to know whether the show has a report and must not read " +
        "the report documents to find out.")]
    public async Task count_by_news_show_id_is_a_parameterised_count_filtered_on_organisation_and_show()
    {
        // Arrange
        var organisationId = _fixture.CreateGuid();
        var newsShowId = _fixture.CreateGuid();
        _storedCount = _fixture.Create<int>();
        var sut = _mocker.CreateInstance<NewsReportRepository>();

        // Act
        var result = await sut.CountByNewsShowId(organisationId, newsShowId);

        // Assert
        result.Should().Be(_storedCount);
        var (query, _) = _queries.Should().ContainSingle().Subject;
        query.QueryText.Should().Be(
            "SELECT VALUE COUNT(1) FROM c WHERE c.newsOrganisationId = @orgId AND c.newsShowId = @newsShowId");
        query.GetQueryParameters().Should().BeEquivalentTo(
            new (string Name, object Value)[]
            {
                ("@orgId", organisationId.ToString()),
                ("@newsShowId", newsShowId.ToString())
            });
    }

    [Fact(DisplayName =
        "Counting a news show's reports is scoped to the owning organisation's partition, because news reports are " +
        "partitioned by organisation id and an unscoped count would fan out across every partition.")]
    public async Task count_by_news_show_id_is_scoped_to_the_organisation_partition()
    {
        // Arrange
        var organisationId = _fixture.CreateGuid();
        var sut = _mocker.CreateInstance<NewsReportRepository>();

        // Act
        await sut.CountByNewsShowId(organisationId, _fixture.CreateGuid());

        // Assert
        var (_, options) = _queries.Should().ContainSingle().Subject;
        options.Should().NotBeNull();
        options!.PartitionKey.Should().Be(new PartitionKey(organisationId.ToString()));
    }

    [Fact(DisplayName =
        "A news show with no reports counts zero, because Cosmos returns no value page for an empty match and the " +
        "publisher must then leave the show out.")]
    public async Task count_by_news_show_id_is_zero_when_no_value_is_returned()
    {
        // Arrange
        _mocker.GetMock<Container>()
            .Setup(c => c.GetItemQueryIterator<int>(
                It.IsAny<QueryDefinition>(), It.IsAny<string>(), It.IsAny<QueryRequestOptions>()))
            .Returns(() => CountIterator(null));
        var sut = _mocker.CreateInstance<NewsReportRepository>();

        // Act
        var result = await sut.CountByNewsShowId(_fixture.CreateGuid(), _fixture.CreateGuid());

        // Assert
        result.Should().Be(0);
    }

    private static FeedIterator<int> CountIterator(int? count) => new SingleCountIterator(count);

    private sealed class SingleCountIterator(int? count) : FeedIterator<int>
    {
        private bool _read;

        public override bool HasMoreResults => !_read;

        public override Task<FeedResponse<int>> ReadNextAsync(CancellationToken cancellationToken = default)
        {
            _read = true;
            return Task.FromResult<FeedResponse<int>>(new Page(count is null ? [] : [count.Value]));
        }

        private sealed class Page(IReadOnlyList<int> items) : FeedResponse<int>
        {
            public override string ContinuationToken => string.Empty;

            public override int Count => items.Count;

            public override string IndexMetrics => string.Empty;

            public override Headers Headers => new();

            public override IEnumerable<int> Resource => items;

            public override HttpStatusCode StatusCode => HttpStatusCode.OK;

            public override CosmosDiagnostics Diagnostics => null!;

            public override IEnumerator<int> GetEnumerator() => items.GetEnumerator();
        }
    }
}
