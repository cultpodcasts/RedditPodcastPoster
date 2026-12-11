using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization;
using RedditPodcastPoster.Models.Cosmos;

namespace RedditPodcastPoster.Models.Search;

/// <summary>Where a queued D1 push stands. <see cref="Abandoned"/> records are kept for visibility and never retried.</summary>
public enum D1SearchPushRetryStatus
{
    Pending,
    Abandoned
}

/// <summary>
/// One document whose D1 push was not confirmed (#1709). It lives in the <c>LookUps</c> container as an item keyed by
/// <see cref="CreateId"/> (one per operation and document id), so a document is queued once however often it fails.
/// The retry job re-sends it after <see cref="DocumentId"/>'s <see cref="NextAttemptUtc"/>; a confirmed push deletes
/// the item. Once <see cref="Attempts"/> reaches the max, the status becomes <see cref="D1SearchPushRetryStatus.Abandoned"/>.
/// All date-times are UTC.
/// </summary>
[CosmosSelector(ModelType.D1SearchPushRetry)]
public sealed class D1SearchPushRetry : CosmosSelector
{
    public D1SearchPushRetry()
    {
        ModelType = ModelType.D1SearchPushRetry;
    }

    /// <summary>The D1 search id (the playable id).</summary>
    [JsonPropertyName("documentId")]
    [JsonPropertyOrder(10)]
    public string DocumentId { get; set; } = string.Empty;

    /// <summary>The operation that failed: <c>Upsert</c> or <c>Delete</c>.</summary>
    [JsonPropertyName("operation")]
    [JsonPropertyOrder(11)]
    public string Operation { get; set; } = string.Empty;

    /// <summary>The class of the failure (for example <c>Timeout</c>, <c>WriterFailed</c>, <c>BuildFailed</c>).</summary>
    [JsonPropertyName("errorClass")]
    [JsonPropertyOrder(12)]
    public string ErrorClass { get; set; } = string.Empty;

    [JsonPropertyName("lastError")]
    [JsonPropertyOrder(13)]
    public string LastError { get; set; } = string.Empty;

    /// <summary>Total sends of this document that were not confirmed, across the write paths and the retry job.</summary>
    [JsonPropertyName("attempts")]
    [JsonPropertyOrder(14)]
    public int Attempts { get; set; }

    [JsonPropertyName("status")]
    [JsonPropertyOrder(15)]
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public D1SearchPushRetryStatus Status { get; set; } = D1SearchPushRetryStatus.Pending;

    [JsonPropertyName("firstFailedUtc")]
    [JsonPropertyOrder(16)]
    public DateTime FirstFailedUtc { get; set; }

    [JsonPropertyName("lastFailedUtc")]
    [JsonPropertyOrder(17)]
    public DateTime LastFailedUtc { get; set; }

    /// <summary>The earliest UTC time the retry job may send this document again.</summary>
    [JsonPropertyName("nextAttemptUtc")]
    [JsonPropertyOrder(18)]
    public DateTime NextAttemptUtc { get; set; }

    /// <summary>
    /// The Cosmos ETag the item was read with (#1715). A save or a delete is conditional on it, so a write made by
    /// another writer after the read is detected rather than overwritten. Null for an item not yet written.
    /// </summary>
    [JsonPropertyName("_etag")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ETag { get; set; }

    /// <summary>The deterministic item id for an operation and document id (MD5 of the pair, as a Guid).</summary>
    public static Guid CreateId(string operation, string documentId)
    {
        var bytes = Encoding.UTF8.GetBytes($"d1-search-push-retry|{operation}|{documentId}");
        return new Guid(MD5.HashData(bytes));
    }
}
