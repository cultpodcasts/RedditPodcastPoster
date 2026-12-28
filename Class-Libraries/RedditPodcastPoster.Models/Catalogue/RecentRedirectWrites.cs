using System.Text.Json.Serialization;
using RedditPodcastPoster.Models.Cosmos;

namespace RedditPodcastPoster.Models.Catalogue;

/// <summary>
/// The one LookUps item listing the redirects written in the last few minutes (#2193). The redirect store is read
/// through a KV binding, which can lag a write by about a minute, so the loop guard reads these as well.
/// </summary>
[CosmosSelector(ModelType.RecentRedirectWrites)]
public sealed class RecentRedirectWrites : CosmosSelector, IFileKeyed
{
    /// <summary>Fixed Cosmos id of the only item of this type.</summary>
    public static readonly Guid DocumentId = Guid.Parse("b7a0f4c2-2d5e-4f0a-9a57-3f2c8a1d6e94");

    public RecentRedirectWrites()
    {
        Id = DocumentId;
        ModelType = ModelType.RecentRedirectWrites;
    }

    [JsonPropertyName("entries")]
    [JsonPropertyOrder(10)]
    public RecentRedirectWrite[] Entries { get; set; } = [];

    [JsonPropertyName("fileKey")]
    [JsonPropertyOrder(1000)]
    public string FileKey => nameof(RecentRedirectWrites);
}

public sealed class RecentRedirectWrite
{
    [JsonPropertyName("key")]
    [JsonPropertyOrder(10)]
    public string Key { get; set; } = "";

    [JsonPropertyName("value")]
    [JsonPropertyOrder(11)]
    public string Value { get; set; } = "";

    [JsonPropertyName("writtenAtUtc")]
    [JsonPropertyOrder(12)]
    public DateTime WrittenAtUtc { get; set; }
}
