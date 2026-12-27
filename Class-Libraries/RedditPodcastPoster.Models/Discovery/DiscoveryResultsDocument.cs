using System.Text.Json.Serialization;
using RedditPodcastPoster.Models.Cosmos;

namespace RedditPodcastPoster.Models.Discovery;

[CosmosSelector(ModelType.Discovery)]
public sealed class DiscoveryResultsDocument : CosmosSelector, IFileKeyed
{
    [JsonPropertyName("fileKey")]
    [JsonPropertyOrder(1000)]
    public string FileKey { get; set; } = "";

    public DiscoveryResultsDocument(
        DateTime discoveryBegan,
        IEnumerable<DiscoveryResult> discoveryResults)
    {
        Id = Guid.NewGuid();
        FileKey = FileKeyFactory.GetFileKey($"dr {Id.ToString()}");
        ModelType = ModelType.Discovery;
        DiscoveryBegan = discoveryBegan;
        DiscoveryResults = discoveryResults;
        State = DiscoveryResultsDocumentState.Unprocessed;
    }

    [JsonPropertyName("state")]
    [JsonConverter(typeof(JsonStringEnumConverter))]
    [JsonPropertyOrder(10)]
    public DiscoveryResultsDocumentState State { get; set; }

    [JsonPropertyName("discoveryBegan")]
    [JsonPropertyOrder(20)]
    public DateTime DiscoveryBegan { get; set; }

    [JsonPropertyName("discoveryResults")]
    [JsonPropertyOrder(500)]
    public IEnumerable<DiscoveryResult> DiscoveryResults { get; set; }

    [JsonPropertyName("excludeSpotify")]
    [JsonPropertyOrder(30)]
    public bool ExcludeSpotify { get; set; }

    [JsonPropertyName("includeYouTube")]
    [JsonPropertyOrder(31)]
    public bool IncludeYouTube { get; set; }

    [JsonPropertyName("includeListenNotes")]
    [JsonPropertyOrder(32)]
    public bool IncludeListenNotes { get; set; }

    [JsonPropertyName("includeTaddy")]
    [JsonPropertyOrder(33)]
    public bool IncludeTaddy { get; set; }

    [JsonPropertyName("enrichListenNotesFromSpotify")]
    [JsonPropertyOrder(40)]
    public bool? EnrichListenNotesFromSpotify { get; set; }

    [JsonPropertyName("enrichFromSpotify")]
    [JsonPropertyOrder(41)]
    public bool? EnrichFromSpotify { get; set; }

    [JsonPropertyName("enrichFromApple")]
    [JsonPropertyOrder(42)]
    public bool? EnrichFromApple { get; set; }

    [JsonPropertyName("searchSince")]
    [JsonPropertyOrder(50)]
    public required string SearchSince { get; set; }

    [JsonPropertyName("preSkipSpotifyUrlResolving")]
    [JsonPropertyOrder(60)]
    public bool PreSkipSpotifyUrlResolving { get; set; }

    [JsonPropertyName("postSkipSpotifyUrlResolving")]
    [JsonPropertyOrder(61)]
    public bool PostSkipSpotifyUrlResolving { get; set; }

    /// <summary>
    /// UTC instant the overdue-review alert (#1782) was claimed for this report (no AI submission after the
    /// overdue threshold). Set once by an ETag-guarded write; cleared when the report is released back to Unprocessed.
    /// </summary>
    [JsonPropertyName("overdueAlertedAt")]
    [JsonPropertyOrder(70)]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DateTime? OverdueAlertedAt { get; set; }
}