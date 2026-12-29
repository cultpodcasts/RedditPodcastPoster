using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Azure.Cosmos;
using RedditPodcastPoster.Persistence.Providers;

namespace RedditPodcastPoster.Persistence.Writes;

/// <summary>
/// The no-op write skip (#1937): a playable or parent whose stored document already says what is about to be written
/// is not written, so its <c>_ts</c> does not move. The stored JSON is compared, not the model read back from it, so a
/// document that still carries retired or legacy-named members is rewritten as before. Anything unreadable or
/// different counts as a change.
/// </summary>
internal static class StoredDocument
{
    /// <summary>
    /// Members the database owns, and a playable's audit log: a record is added because something else changed, so
    /// the log is never a change of its own.
    /// </summary>
    private static readonly string[] IgnoredMembers = ["_rid", "_self", "_etag", "_attachments", "_ts", "auditLog"];

    /// <summary>The options the Cosmos serialiser writes with, so that items are compared in their written form.</summary>
    private static readonly JsonSerializerOptions Written = new JsonSerializerOptionsProvider().GetJsonSerializerOptions();

    /// <returns>The stored document, or null when there is none.</returns>
    public static async Task<JsonElement?> Read(Container container, string id, PartitionKey partitionKey)
    {
        try
        {
            var response = await container.ReadItemAsync<JsonElement>(id, partitionKey);
            return response?.Resource is { ValueKind: JsonValueKind.Object } document ? document : null;
        }
        catch (CosmosException ex) when (ex.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }
    }

    public static T? As<T>(JsonElement? stored) where T : class => stored?.Deserialize<T>(Written);

    public static bool Matches<T>(JsonElement? stored, T item) where T : class =>
        stored is { } document &&
        JsonNode.DeepEquals(
            Comparable(JsonObject.Create(document)),
            Comparable(JsonSerializer.SerializeToNode(item, item.GetType(), Written)));

    /// <summary>
    /// For an ETag-guarded replace: true only when the stored document is still the one the ETag was taken from
    /// and already says the same. A stale ETag is left to the replace to refuse.
    /// </summary>
    public static bool Matches<T>(JsonElement? stored, T item, string etag) where T : class =>
        stored is { } document &&
        document.TryGetProperty("_etag", out var storedETag) &&
        storedETag.GetString() == etag &&
        Matches(stored, item);

    private static JsonNode? Comparable(JsonNode? node)
    {
        if (node is JsonObject document)
        {
            foreach (var member in IgnoredMembers)
            {
                document.Remove(member);
            }
        }

        return node;
    }
}
