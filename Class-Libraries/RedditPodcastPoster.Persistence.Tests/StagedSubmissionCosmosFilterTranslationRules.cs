using System.Linq.Expressions;
using FluentAssertions;
using Microsoft.Azure.Cosmos;
using Microsoft.Azure.Cosmos.Linq;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.Models.StagedSubmissions;
using RedditPodcastPoster.Persistence.Providers;
using RedditPodcastPoster.Persistence.Repositories;

namespace RedditPodcastPoster.Persistence.Tests;

/// <summary>
/// #1678: <see cref="StagedSubmissionRepository"/> queries hand these selectors to the Cosmos LINQ provider. These
/// facts prove the SQL uses the stored camelCase names and enum names, because a wrong translation would match nothing
/// in production while in-memory rules still pass.
/// </summary>
public class StagedSubmissionCosmosFilterTranslationRules : IDisposable
{
    private readonly DomainTestFixture _fixture = new();
    private readonly CosmosClient _client;

    public StagedSubmissionCosmosFilterTranslationRules()
    {
        _client = new CosmosClient(
            "https://synthetic.documents.example:443/",
            Convert.ToBase64String(_fixture.CreateGuid().ToByteArray()),
            new CosmosClientOptions
            {
                UseSystemTextJsonSerializerWithOptions = new JsonSerializerOptionsProvider().GetJsonSerializerOptions()
            });
    }

    public void Dispose() => _client.Dispose();

    private string ToSql(Expression<Func<StagedSubmission, bool>> filter) =>
        _client.GetContainer("db", "StagedSubmissions").GetItemLinqQueryable<StagedSubmission>()
            .Where(filter)
            .ToQueryDefinition()
            .QueryText;

    [Fact(DisplayName =
        "When looking for an already-staged item by URL, then the SQL checks ARRAY_CONTAINS on normalisedUrls and " +
        "only the active state names (Staged, AwaitingSupervisorReview, Committing), because a committed or " +
        "discarded item must not block a new submit of the same link.")]
    public void active_by_normalised_url_translates()
    {
        // Arrange
        var url = _fixture.Create<Uri>().ToString();

        // Act
        var sql = ToSql(StagedSubmissionCosmosFilters.ActiveWithNormalisedUrl(url));

        // Assert
        sql.Should().Contain("ARRAY_CONTAINS(root[\"normalisedUrls\"]");
        sql.Should().Contain(url);
        sql.Should().Contain("root[\"state\"]");
        sql.Should().Contain("\"Staged\"");
        sql.Should().Contain("\"AwaitingSupervisorReview\"");
        sql.Should().Contain("\"Committing\"");
        sql.Should().NotContain("\"Committed\"");
        sql.Should().NotContain("\"Discarded\"");
    }

    [Fact(DisplayName =
        "When listing by state, then the SQL compares the stored state name, because states are stored as names, " +
        "not numbers.")]
    public void in_state_translates_to_name()
    {
        // Arrange
        var state = StagedSubmissionState.AwaitingSupervisorReview;

        // Act
        var sql = ToSql(StagedSubmissionCosmosFilters.InState(state));

        // Assert
        sql.Should().Contain("(root[\"state\"] = \"AwaitingSupervisorReview\")");
    }

    [Fact(DisplayName =
        "When listing a submitter's own items, then the SQL filters on submitter.subject, because Submitters may " +
        "only see their own staged items.")]
    public void submitted_by_translates_to_nested_subject()
    {
        // Arrange
        var subject = _fixture.Create<string>();

        // Act
        var sql = ToSql(StagedSubmissionCosmosFilters.SubmittedBy(subject));

        // Assert
        sql.Should().Contain("root[\"submitter\"][\"subject\"]");
        sql.Should().Contain(subject);
    }
}
