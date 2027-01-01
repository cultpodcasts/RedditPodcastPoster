using System.Text.Json.Nodes;
using Microsoft.Azure.Cosmos;

namespace RedditPodcastPoster.Persistence.Repositories;

/// <summary>
/// The rename cascade's write of a news show's denormalised <c>newsOrganisationName</c> (#1650). It is one
/// single-operation Cosmos patch that touches only <see cref="Path"/>, so the indexer-owned <c>lastIndexed</c>,
/// <c>latestReleased</c> and <c>indexing</c> members, and a curator edit saved at the same time, are never
/// overwritten (a full-document <c>Save</c> upsert would write back whatever the rename read). A set is idempotent:
/// repeating it with the same name changes nothing, so a retried rename is safe. A news podcast stores the member
/// under the same name and is patched the same way (ADR 0008).
/// </summary>
public static class NewsShowOrganisationNamePatchOperations
{
    /// <summary>JSON name of <c>NewsShow.NewsOrganisationName</c>.</summary>
    public const string Member = "newsOrganisationName";

    public const string Path = "/" + Member;

    public static PatchOperation Build(string newsOrganisationName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(newsOrganisationName);
        return PatchOperation.Set(Path, newsOrganisationName);
    }

    /// <summary>Applies the set. Returns false when the news show no longer exists (deleted mid-rename).</summary>
    internal static async Task<bool> Apply(Container container, Guid id, string newsOrganisationName)
    {
        try
        {
            await container.PatchItemAsync<JsonObject>(
                id.ToString(), new PartitionKey(id.ToString()), [Build(newsOrganisationName)],
                new PatchItemRequestOptions { EnableContentResponseOnWrite = false });
        }
        catch (CosmosException ex) when (ex.StatusCode == System.Net.HttpStatusCode.NotFound)
        {
            return false;
        }

        return true;
    }
}
