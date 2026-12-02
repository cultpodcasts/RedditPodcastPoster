using System.Linq.Expressions;
using FluentAssertions;
using Microsoft.Azure.Cosmos;
using Microsoft.Azure.Cosmos.Linq;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.Models.News;
using RedditPodcastPoster.Persistence.Abstractions.Episodes;
using RedditPodcastPoster.Persistence.Providers;
using RedditPodcastPoster.PodcastServices.Updaters;

namespace RedditPodcastPoster.Persistence.Tests;

/// <summary>
/// #1640: <c>INewsShowRepository.GetBy</c> / <c>GetAllBy</c> hand their selector expressions to the Cosmos LINQ
/// provider. The "shows of this outlet" selector is the obvious next-slice query; these facts prove the SDK turns it
/// into SQL over the stored camelCase name, because a wrong translation would match no show in production.
/// </summary>
public class NewsShowCosmosFilterTranslationRules : IDisposable
{
    private readonly DomainTestFixture _fixture = new();

    private readonly CosmosClient _client;

    public NewsShowCosmosFilterTranslationRules()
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

    private QueryDefinition ToCosmosQuery(Expression<Func<NewsShow, bool>> filter) =>
        _client.GetContainer("db", "catalogue").GetItemLinqQueryable<NewsShow>()
            .Where(filter)
            .ToQueryDefinition();

    private QueryDefinition ToNewsReportCosmosQuery(Expression<Func<NewsReport, bool>> filter) =>
        _client.GetContainer("db", "catalogue").GetItemLinqQueryable<NewsReport>()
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

    [Fact(DisplayName =
        "When a news show is looked up by YouTube channel, then the Cosmos SQL matches the main indexing.youTubeChannelId or an EXISTS over additionalYouTubeChannels[].youTubeChannelId with the stored camelCase names, because a wrong translation would match no show in production while the in-memory rules still pass (#1644).")]
    public void holds_channel_translates_to_main_or_additional_channel()
    {
        // Arrange
        var channelId = _fixture.CreateYouTubeChannelId();

        // Act
        var sql = ToCosmosQuery(NewsShowCosmosFilters.HoldsYouTubeChannel(channelId)).QueryText;

        // Assert
        sql.Should().Contain("root[\"indexing\"][\"youTubeChannelId\"]");
        sql.Should().Contain("EXISTS(");
        sql.Should().Contain("root[\"additionalYouTubeChannels\"]");
        sql.Should().MatchRegex("\\[\"additionalYouTubeChannels\"\\][\\s\\S]*\\[\"youTubeChannelId\"\\]");
        sql.Should().Contain(channelId);
        sql.Should().NotContain("YouTubeChannelId\"]");
        sql.Should().NotContain("AdditionalYouTubeChannels");
        sql.Should().NotContain("Indexing");
    }

    [Fact(DisplayName =
        "When another news show is checked for a YouTube channel during an edit, then the Cosmos SQL excludes the edited show's id and keeps the main-or-additional channel match with camelCase names, because the uniqueness and channel-wide claim checks must see a channel held by another show (#1644).")]
    public void other_holds_channel_translates_with_id_exclusion()
    {
        // Arrange
        var channelId = _fixture.CreateYouTubeChannelId();
        var editedId = _fixture.CreateGuid();

        // Act
        var sql = ToCosmosQuery(NewsShowCosmosFilters.OtherHoldsYouTubeChannel(editedId, channelId)).QueryText;

        // Assert
        sql.Should().Contain("root[\"id\"] != ");
        sql.Should().Contain(editedId.ToString());
        sql.Should().Contain("root[\"indexing\"][\"youTubeChannelId\"]");
        sql.Should().Contain("EXISTS(");
        sql.Should().Contain("root[\"additionalYouTubeChannels\"]");
        sql.Should().MatchRegex("\\[\"additionalYouTubeChannels\"\\][\\s\\S]*\\[\"youTubeChannelId\"\\]");
        sql.Should().NotContain("AdditionalYouTubeChannels");
    }

    [Fact(DisplayName =
        "When discovery loads the news shows that can own an episode, then the Cosmos SQL selects those with indexing or additionalYouTubeChannels by their camelCase names, because a show with only additional channels still owns their videos (#1644).")]
    public void has_indexing_or_additional_channels_translates_to_camel_case()
    {
        // Arrange
        // The filter takes no arguments; the client is synthetic.

        // Act
        var sql = ToCosmosQuery(NewsShowCosmosFilters.HasIndexingOrAdditionalYouTubeChannels()).QueryText;

        // Assert
        sql.Should().Contain("root[\"indexing\"]");
        sql.Should().Contain("root[\"additionalYouTubeChannels\"]");
        sql.Should().NotContain("AdditionalYouTubeChannels");
        sql.Should().NotContain("Indexing");
    }

    [Fact(DisplayName =
        "When news reports are filtered by newsShowId inside an organisation partition (show submit, discovery " +
        "counts, and interrupted TV-to-NewsShow resume), then the Cosmos SQL filters on the stored camelCase " +
        "newsShowId, because a wrong translation would miss show reports in production (#1644).")]
    public void report_news_show_id_selector_translates_to_camel_case()
    {
        // Arrange
        var showId = _fixture.CreateGuid();

        // Act
        var sql = ToNewsReportCosmosQuery(report => report.NewsShowId == showId).QueryText;

        // Assert
        sql.Should().Contain("root[\"newsShowId\"]");
        sql.Should().Contain(showId.ToString());
        sql.Should().NotContain("NewsShowId");
    }

    [Fact(DisplayName =
        "When the catalogue parent updater scopes a release-window news report filter to one news show, then the " +
        "composed Cosmos SQL keeps the releaseSort window and filters on the stored camelCase newsShowId with the " +
        "show's id, because the helper is the only thing that keeps other shows' reports out of a show's discovery " +
        "counts and a wrong translation would miss or leak reports in production (#1644).")]
    public void catalogue_parents_updater_with_news_show_translates_to_camel_case_with_show_id()
    {
        // Arrange
        var showId = _fixture.CreateGuid();
        var since = DomainTestFixture.UtcDaysAgo(7);
        var baseFilter = PlayableCosmosFilters.ReleasedOnOrAfter<NewsReport>(since);

        // Act
        var sql = ToNewsReportCosmosQuery(CatalogueParentsUpdater.WithNewsShow(showId, baseFilter)).QueryText;

        // Assert
        sql.Should().Contain("root[\"releaseSort\"]");
        sql.Should().Contain("root[\"newsShowId\"]");
        sql.Should().Contain(showId.ToString());
        sql.Should().NotContain("NewsShowId");
        sql.Should().NotContain("ReleaseSort");
    }
}
