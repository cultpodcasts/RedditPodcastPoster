using System.Linq.Expressions;
using FluentAssertions;
using Microsoft.Azure.Cosmos;
using Microsoft.Azure.Cosmos.Linq;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.Models.News;
using RedditPodcastPoster.Persistence.Providers;

namespace RedditPodcastPoster.Persistence.Tests;

/// <summary>
/// #1640: <c>INewsShowRepository.GetBy</c> / <c>GetAllBy</c> hand their selector expressions to the Cosmos LINQ
/// provider. The "shows of this outlet" selector is the obvious next-slice query; these facts prove the SDK turns it
/// into SQL over the stored camelCase name, because a wrong translation would match no show in production.
/// </summary>
public class NewsShowCosmosFilterTranslationRules : IDisposable
{
    private readonly DomainTestFixture _fixture = new();

    private readonly CosmosClient _client = new(
        "https://synthetic.documents.example:443/",
        Convert.ToBase64String(Guid.NewGuid().ToByteArray()),
        new CosmosClientOptions
        {
            UseSystemTextJsonSerializerWithOptions = new JsonSerializerOptionsProvider().GetJsonSerializerOptions()
        });

    public void Dispose() => _client.Dispose();

    private QueryDefinition ToCosmosQuery(Expression<Func<NewsShow, bool>> filter) =>
        _client.GetContainer("db", "catalogue").GetItemLinqQueryable<NewsShow>()
            .Where(filter)
            .ToQueryDefinition();

    [Fact(DisplayName =
        "When news shows are selected by owning news organisation, then the Cosmos SQL filters on the stored camelCase newsOrganisationId with the organisation's id, because a wrong translation would match no show of that outlet in production (#1640).")]
    public void news_organisation_id_selector_translates_to_camel_case()
    {
        // Arrange
        var organisationId = _fixture.CreateGuid();

        // Act
        var sql = ToCosmosQuery(show => show.NewsOrganisationId == organisationId).QueryText;

        // Assert
        sql.Should().Contain("root[\"newsOrganisationId\"]");
        sql.Should().Contain(organisationId.ToString());
        sql.Should().NotContain("NewsOrganisationId");
    }
}
