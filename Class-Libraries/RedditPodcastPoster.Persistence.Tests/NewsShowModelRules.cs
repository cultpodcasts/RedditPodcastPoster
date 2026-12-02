using System.Text.Json;
using System.Text.Json.Nodes;
using FluentAssertions;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.Models.Catalogue;
using RedditPodcastPoster.Models.Cosmos;
using RedditPodcastPoster.Models.News;
using RedditPodcastPoster.Persistence.Providers;

namespace RedditPodcastPoster.Persistence.Tests;

/// <summary>
/// #1640: <see cref="NewsShow"/> is a new Cosmos document and <see cref="NewsReport.NewsShowId"/> /
/// <see cref="NewsReport.NewsShowName"/> are new members on an existing document. These rules pin the stored JSON
/// contract so later slices (indexer, cascade, search projection) cannot silently change the document shape.
/// </summary>
public class NewsShowModelRules
{
    private readonly DomainTestFixture _fixture = new();

    private static JsonSerializerOptions CosmosOptions => new JsonSerializerOptionsProvider().GetJsonSerializerOptions();

    private static JsonObject Store<T>(T document) =>
        (JsonObject) JsonSerializer.SerializeToNode(document, CosmosOptions)!;

    private static IEnumerable<string> Keys(JsonObject document) => document.Select(pair => pair.Key);

    [Fact(DisplayName =
        "A news show is stored with the NewsShow model type discriminator under type, its own id and name, and the owning outlet's id and name under newsOrganisationId and newsOrganisationName, because the container selector and every later query read those stored names.")]
    public void news_show_is_stored_with_discriminator_and_outlet_wire_names()
    {
        // Arrange
        var name = _fixture.CreateTitle();
        var organisationId = _fixture.CreateGuid();
        var organisationName = _fixture.CreateTitle();
        var show = new NewsShow(name)
        {
            NewsOrganisationId = organisationId,
            NewsOrganisationName = organisationName
        };

        // Act
        var stored = Store(show);

        // Assert
        stored["type"]!.GetValue<string>().Should().Be(nameof(ModelType.NewsShow));
        stored["id"]!.GetValue<Guid>().Should().Be(show.Id);
        stored["name"]!.GetValue<string>().Should().Be(name);
        stored["fileKey"]!.GetValue<string>().Should().NotBeNullOrWhiteSpace();
        stored["newsOrganisationId"]!.GetValue<Guid>().Should().Be(organisationId);
        stored["newsOrganisationName"]!.GetValue<string>().Should().Be(organisationName);
    }

    [Fact(DisplayName =
        "A news show with no indexing settings and no additional YouTube channels writes neither indexing nor additionalYouTubeChannels, because an unset block must be absent from the stored document rather than null.")]
    public void unset_indexing_and_additional_channels_are_omitted()
    {
        // Arrange
        var show = new NewsShow(_fixture.CreateTitle()) { NewsOrganisationId = _fixture.CreateGuid() };

        // Act
        var stored = Store(show);

        // Assert
        show.Indexing.Should().BeNull();
        show.AdditionalYouTubeChannels.Should().BeNull();
        Keys(stored).Should().NotContain("indexing");
        Keys(stored).Should().NotContain("additionalYouTubeChannels");
    }

    [Fact(DisplayName =
        "A news show's indexing settings and additional YouTube channels round-trip through the Cosmos serializer as top-level indexing and additionalYouTubeChannels (not nested), because the show owns its channels and the indexer reads them from the stored document.")]
    public void news_show_round_trips_indexing_and_additional_channels()
    {
        // Arrange
        var main = _fixture.CreateYouTubeChannelId();
        var extra = _fixture.CreateYouTubeChannelId();
        var extraPlaylist = _fixture.CreateYouTubePlaylistId();
        var organisationId = _fixture.CreateGuid();
        var show = new NewsShow(_fixture.CreateTitle())
        {
            NewsOrganisationId = organisationId,
            NewsOrganisationName = _fixture.CreateTitle(),
            Indexing = new CatalogueIndexingSource { YouTubeChannelId = main },
            AdditionalYouTubeChannels = [AdditionalYouTubeChannel.ForPlaylist(extra, extraPlaylist)]
        };

        // Act
        var json = JsonSerializer.Serialize(show, CosmosOptions);
        var read = JsonSerializer.Deserialize<NewsShow>(json, CosmosOptions)!;

        // Assert
        var stored = JsonNode.Parse(json)!.AsObject();
        stored["indexing"]!["youTubeChannelId"]!.GetValue<string>().Should().Be(main);
        stored["indexing"]!.AsObject().Select(pair => pair.Key).Should().NotContain("additionalYouTubeChannels");
        stored["additionalYouTubeChannels"]!.AsArray()[0]!["youTubePlaylistId"]!.GetValue<string>()
            .Should().Be(extraPlaylist);
        read.Id.Should().Be(show.Id);
        read.ModelType.Should().Be(ModelType.NewsShow);
        read.Name.Should().Be(show.Name);
        read.FileKey.Should().Be(show.FileKey);
        read.NewsOrganisationId.Should().Be(organisationId);
        read.NewsOrganisationName.Should().Be(show.NewsOrganisationName);
        read.Indexing!.YouTubeChannelId.Should().Be(main);
        read.AdditionalYouTubeChannels!.Select(c => c.YouTubeChannelId).Should().Equal(extra);
        read.AdditionalYouTubeChannels![0].YouTubePlaylistId.Should().Be(extraPlaylist);
    }

    [Fact(DisplayName =
        "A news show's additional YouTube channels are stored trimmed, without blank channel ids or repeated channels (the first entry wins), and an all-blank list becomes null and is not written, because a channel is held once and an empty list must not change the document shape.")]
    public void news_show_additional_channels_are_normalised()
    {
        // Arrange
        var first = _fixture.CreateYouTubeChannelId();
        var second = _fixture.CreateYouTubeChannelId();
        var playlist = _fixture.CreateYouTubePlaylistId();
        var show = new NewsShow(_fixture.CreateTitle());
        var blankOnly = new NewsShow(_fixture.CreateTitle());

        // Act
        show.AdditionalYouTubeChannels =
        [
            AdditionalYouTubeChannel.ForPlaylist($" {first} ", $" {playlist} "),
            AdditionalYouTubeChannel.ChannelWide(""),
            AdditionalYouTubeChannel.ForPlaylist(second, "  "),
            AdditionalYouTubeChannel.ChannelWide(first)
        ];
        blankOnly.AdditionalYouTubeChannels = [AdditionalYouTubeChannel.ChannelWide("   ")];
        var storedBlankOnly = Store(blankOnly);

        // Assert
        show.AdditionalYouTubeChannels!.Select(c => c.YouTubeChannelId).Should().Equal(first, second);
        show.AdditionalYouTubeChannels![0].YouTubePlaylistId.Should().Be(playlist);
        show.AdditionalYouTubeChannels[1].YouTubePlaylistId.Should().BeNull();
        blankOnly.AdditionalYouTubeChannels.Should().BeNull();
        Keys(storedBlankOnly).Should().NotContain("additionalYouTubeChannels");
    }

    [Fact(DisplayName =
        "A news report with no show omits newsShowId and newsShowName from the stored document, and keeps writing newsOrganisationId and newsOrganisationName, because existing desk-report documents and search projections must not change shape.")]
    public void desk_report_omits_show_members()
    {
        // Arrange
        var report = new NewsReport(_fixture.CreateTitle())
        {
            NewsOrganisationId = _fixture.CreateGuid(),
            NewsOrganisationName = _fixture.CreateTitle()
        };

        // Act
        var stored = Store(report);
        var read = JsonSerializer.Deserialize<NewsReport>(stored.ToJsonString(), CosmosOptions)!;

        // Assert
        Keys(stored).Should().NotContain("newsShowId");
        Keys(stored).Should().NotContain("newsShowName");
        Keys(stored).Should().Contain("newsOrganisationId");
        Keys(stored).Should().Contain("newsOrganisationName");
        read.NewsShowId.Should().BeNull();
        read.NewsShowName.Should().BeNull();
    }

    [Fact(DisplayName =
        "A news report under a show writes the show's id and name as newsShowId and newsShowName beside the outlet's, and reads them back, because a show report must keep its show through the stored document.")]
    public void show_report_writes_show_members()
    {
        // Arrange
        var showId = _fixture.CreateGuid();
        var showName = _fixture.CreateTitle();
        var organisationId = _fixture.CreateGuid();
        var report = new NewsReport(_fixture.CreateTitle())
        {
            NewsOrganisationId = organisationId,
            NewsOrganisationName = _fixture.CreateTitle(),
            NewsShowId = showId,
            NewsShowName = showName
        };

        // Act
        var stored = Store(report);
        var read = JsonSerializer.Deserialize<NewsReport>(stored.ToJsonString(), CosmosOptions)!;

        // Assert
        stored["newsShowId"]!.GetValue<Guid>().Should().Be(showId);
        stored["newsShowName"]!.GetValue<string>().Should().Be(showName);
        stored["newsOrganisationId"]!.GetValue<Guid>().Should().Be(organisationId);
        stored["type"]!.GetValue<string>().Should().Be(nameof(ModelType.NewsReport));
        read.NewsShowId.Should().Be(showId);
        read.NewsShowName.Should().Be(showName);
        read.NewsOrganisationId.Should().Be(organisationId);
    }
}
