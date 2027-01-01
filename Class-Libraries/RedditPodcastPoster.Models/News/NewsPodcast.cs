using System.Text.Json.Serialization;
using RedditPodcastPoster.Models.Cosmos;
using RedditPodcastPoster.Models.Podcasts;

namespace RedditPodcastPoster.Models.News;

/// <summary>
/// A podcast owned by a <see cref="NewsOrganisation"/> (ADR 0008), stored in the <c>NewsPodcasts</c> container. A
/// sibling of <see cref="Podcast"/>, not a subtype, so it never passes for a standalone podcast. Its own podcast
/// fields are its indexing settings, so it has no separate <c>indexing</c> block. It keeps the id and file key of the
/// podcast it was transferred from, and that id is never in both containers outside a transfer.
/// </summary>
[CosmosSelector(ModelType.NewsPodcast)]
public sealed class NewsPodcast : PodcastBase, INewsOrganisationChild
{
    public NewsPodcast()
    {
        ModelType = ModelType.NewsPodcast;
    }

    /// <inheritdoc />
    [JsonPropertyName("newsOrganisationId")]
    [JsonPropertyOrder(3)]
    public Guid NewsOrganisationId { get; set; }

    /// <inheritdoc />
    [JsonPropertyName("newsOrganisationName")]
    [JsonPropertyOrder(90)]
    public string? NewsOrganisationName { get; set; }
}
