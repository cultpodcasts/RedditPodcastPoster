using System.Text.Json.Serialization;
using RedditPodcastPoster.Models.Cosmos;

namespace RedditPodcastPoster.Models.Podcasts;

/// <summary>
/// Cosmos document for Index-flow Spotify/Apple episode-lookup miss memory (#1558). One document per podcast:
/// <see cref="CosmosSelector.Id"/> is the podcast Guid (partition <c>/id</c>). Rows are the same shape as
/// <see cref="EpisodeLookupMiss"/>. Deleted when empty. Never stored on <see cref="Podcast"/> or Episode.
/// </summary>
[CosmosSelector(ModelType.EpisodeLookupMisses)]
public sealed class EpisodeLookupMisses : CosmosSelector
{
    public EpisodeLookupMisses()
    {
        ModelType = ModelType.EpisodeLookupMisses;
    }

    [JsonPropertyName("misses")]
    [JsonPropertyOrder(10)]
    public List<EpisodeLookupMiss> Misses { get; set; } = [];
}
