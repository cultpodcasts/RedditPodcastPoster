using System.Text.Json.Serialization;
using RedditPodcastPoster.Models.Cosmos;

namespace RedditPodcastPoster.Models.Social;

/// <summary>
/// Cosmos LookUps singleton: the curator's ordered list of items to post to X first (#1947 / #1990,
/// docs/budgeted-x-posting.md section 4). Operational state, so it is not <see cref="IFileKeyed"/>, never in search
/// (same stance as <see cref="XDailyPostSpend"/>). Entries are references by episode id, which is globally unique;
/// a stale entry (missing, tweeted or ineligible item) is ignored by the reader, never purged here. Nothing in the
/// posting path reads it until the ranker is given it.
/// </summary>
[CosmosSelector(ModelType.XPostCuratorOrder)]
public sealed class XPostCuratorOrder : CosmosSelector
{
    public static readonly Guid _Id = Guid.Parse("a3b71c5e-92d4-4e08-8f16-0c6d2e5b7a49");

    public XPostCuratorOrder()
    {
        Id = _Id;
        ModelType = ModelType.XPostCuratorOrder;
    }

    /// <summary>Items in posting order; <see cref="XPostCuratorOrderItem.Rank"/> ascends from zero.</summary>
    [JsonPropertyName("items")]
    [JsonPropertyOrder(10)]
    public List<XPostCuratorOrderItem> Items { get; set; } = [];

    /// <summary>When the order was last written, UTC.</summary>
    [JsonPropertyName("updatedUtc")]
    [JsonPropertyOrder(11)]
    public DateTime UpdatedUtc { get; set; }
}

/// <summary>One ordered reference: the episode id, its content kind name, and its zero-based rank.</summary>
public sealed class XPostCuratorOrderItem
{
    [JsonPropertyName("id")]
    [JsonPropertyOrder(1)]
    public Guid Id { get; set; }

    /// <summary>A <c>ContentKind</c> name: Episode, TvShowEpisode, Film or NewsReport.</summary>
    [JsonPropertyName("kind")]
    [JsonPropertyOrder(2)]
    public string Kind { get; set; } = string.Empty;

    [JsonPropertyName("rank")]
    [JsonPropertyOrder(3)]
    public int Rank { get; set; }
}

/// <summary>Reads the stored order tolerantly: the ranker's input must never throw on a malformed document.</summary>
public static class XPostCuratorOrderRanks
{
    /// <summary>
    /// Episode id to rank. Empty ids and negative ranks are dropped; for a repeated id the lowest rank wins.
    /// A null order (nothing stored) is an empty map.
    /// </summary>
    public static IReadOnlyDictionary<Guid, int> ToRanks(XPostCuratorOrder? order)
    {
        var ranks = new Dictionary<Guid, int>();
        if (order?.Items == null)
        {
            return ranks;
        }

        foreach (var item in order.Items)
        {
            if (item == null || item.Id == Guid.Empty || item.Rank < 0)
            {
                continue;
            }

            if (!ranks.TryGetValue(item.Id, out var existing) || item.Rank < existing)
            {
                ranks[item.Id] = item.Rank;
            }
        }

        return ranks;
    }
}
