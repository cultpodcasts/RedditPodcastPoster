using System.Net;
using Microsoft.Azure.Cosmos;

namespace CosmosDbDownloader;

/// <summary>
/// For a container that may not exist yet (created by a later infrastructure deploy): a Cosmos 404 on the count means
/// "no container", so the caller can skip it. Any other failure still surfaces.
/// </summary>
public static class OptionalContainer
{
    /// <returns>The count, or null when Cosmos reports the container (or database) as not found.</returns>
    public static async Task<int?> CountOrNullWhenMissing(Func<Task<int>> count)
    {
        try
        {
            return await count();
        }
        catch (CosmosException ex) when (ex.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }
    }
}
