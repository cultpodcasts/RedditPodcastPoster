using System.Linq.Expressions;
using FluentAssertions;
using Microsoft.Azure.Cosmos;
using Microsoft.Azure.Cosmos.Linq;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.Models.Podcasts;
using RedditPodcastPoster.Persistence.Abstractions.Episodes;
using RedditPodcastPoster.Persistence.Providers;
using Xunit;

namespace RedditPodcastPoster.Persistence.Tests;

/// <summary>
/// #1615: podcasts hold YouTube channels as main <c>youTubeChannelId</c> or <c>additionalYouTubeChannels[]</c>. These
/// facts pin the Cosmos SDK SQL so owner lookup / uniqueness / claim checks match production camelCase names.
/// </summary>
public class PodcastCosmosFilterTranslationRules : IDisposable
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

    private QueryDefinition ToCosmosQuery(Expression<Func<Podcast, bool>> filter) =>
        _client.GetContainer("db", "catalogue").GetItemLinqQueryable<Podcast>()
            .Where(filter)
            .ToQueryDefinition();

    [Fact(DisplayName =
        "When a podcast is looked up by YouTube channel, then the Cosmos SQL matches the main youTubeChannelId or an EXISTS over additionalYouTubeChannels[].youTubeChannelId with camelCase names (#1615).")]
    public void holds_channel_translates_to_main_or_additional_channel()
    {
        // Arrange
        var channelId = _fixture.CreateYouTubeChannelId();

        // Act
        var sql = ToCosmosQuery(PodcastCosmosFilters.HoldsYouTubeChannel(channelId)).QueryText;

        // Assert
        sql.Should().Contain("root[\"youTubeChannelId\"]");
        sql.Should().Contain("EXISTS(");
        sql.Should().Contain("root[\"additionalYouTubeChannels\"]");
        sql.Should().MatchRegex("\\[\"additionalYouTubeChannels\"\\][\\s\\S]*\\[\"youTubeChannelId\"\\]");
        sql.Should().Contain(channelId);
        sql.Should().NotContain("YouTubeChannelId\"]");
        sql.Should().NotContain("AdditionalYouTubeChannels");
    }

    [Fact(DisplayName =
        "When another podcast is checked for a YouTube channel during an edit, then the Cosmos SQL excludes the edited podcast's id and keeps the main-or-additional match (#1615).")]
    public void other_holds_channel_translates_with_id_exclusion()
    {
        // Arrange
        var channelId = _fixture.CreateYouTubeChannelId();
        var editedId = _fixture.CreateGuid();

        // Act
        var sql = ToCosmosQuery(PodcastCosmosFilters.OtherHoldsYouTubeChannel(editedId, channelId)).QueryText;

        // Assert
        sql.Should().Contain("root[\"id\"] != ");
        sql.Should().Contain(editedId.ToString());
        sql.Should().Contain("root[\"youTubeChannelId\"]");
        sql.Should().Contain("EXISTS(");
        sql.Should().Contain("root[\"additionalYouTubeChannels\"]");
        sql.Should().NotContain("AdditionalYouTubeChannels");
    }
}
