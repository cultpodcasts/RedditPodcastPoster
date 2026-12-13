using System.Text.Json.Nodes;
using Microsoft.Azure.Cosmos;

namespace RedditPodcastPoster.Persistence.Repositories;

/// <summary>
/// The news show rename's write (#1414): one Cosmos patch that sets only <c>/name</c> and <c>/fileKey</c>, so the
/// indexer-owned <c>lastIndexed</c>, <c>latestReleased</c> and <c>indexing</c> members, and a curator edit saved at the
/// same time, are never overwritten (a full-document <c>Save</c> upsert would write back whatever the rename read).
/// A set is idempotent, so a retried rename is safe.
/// </summary>
public static class NewsShowRenamePatchOperations
{
    public const string NamePath = "/name";
    public const string FileKeyPath = "/fileKey";

    public static IReadOnlyList<PatchOperation> Build(string name, string fileKey)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentException.ThrowIfNullOrWhiteSpace(fileKey);
        return [PatchOperation.Set(NamePath, name), PatchOperation.Set(FileKeyPath, fileKey)];
    }

    /// <summary>Applies the set. Returns false when the news show no longer exists (deleted mid-rename).</summary>
    internal static async Task<bool> Apply(Container container, Guid id, string name, string fileKey)
    {
        try
        {
            await container.PatchItemAsync<JsonObject>(
                id.ToString(), new PartitionKey(id.ToString()), Build(name, fileKey).ToList(),
                new PatchItemRequestOptions { EnableContentResponseOnWrite = false });
        }
        catch (CosmosException ex) when (ex.StatusCode == System.Net.HttpStatusCode.NotFound)
        {
            return false;
        }

        return true;
    }
}
