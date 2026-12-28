using System.Net;
using Microsoft.Azure.Cosmos;
using RedditPodcastPoster.Models.Catalogue;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;

namespace RedditPodcastPoster.Persistence.Lookups;

/// <summary>One item in LookUps. Every change is create or If-Match replace, so concurrent writers lose nothing.</summary>
public sealed class RecentRedirectStore(Container lookUpsContainer) : IRecentRedirectStore
{
    private const int Attempts = 5;

    private static readonly string Id = RecentRedirectWrites.DocumentId.ToString();

    public async Task<IReadOnlyDictionary<string, string>> GetSince(DateTime sinceUtc)
    {
        var (document, _) = await Read();
        return document.Entries
            .Where(x => x.WrittenAtUtc >= sinceUtc)
            .ToDictionary(x => x.Key, x => x.Value, StringComparer.Ordinal);
    }

    public async Task Record(IReadOnlyDictionary<string, string> writes, DateTime nowUtc, DateTime sinceUtc)
    {
        for (var attempt = 1;; attempt++)
        {
            var (document, etag) = await Read();
            document.Entries = document.Entries
                .Where(x => x.WrittenAtUtc >= sinceUtc && !writes.ContainsKey(x.Key))
                .Concat(writes.Select(x => new RecentRedirectWrite
                    { Key = x.Key, Value = x.Value, WrittenAtUtc = nowUtc }))
                .ToArray();
            try
            {
                if (etag is null)
                {
                    await lookUpsContainer.CreateItemAsync(document, new PartitionKey(Id));
                }
                else
                {
                    await lookUpsContainer.ReplaceItemAsync(document, Id, new PartitionKey(Id),
                        new ItemRequestOptions {IfMatchEtag = etag});
                }

                return;
            }
            catch (CosmosException ex) when (attempt < Attempts &&
                                             ex.StatusCode is HttpStatusCode.Conflict
                                                 or HttpStatusCode.PreconditionFailed)
            {
                // Another writer got in; read again.
            }
        }
    }

    private async Task<(RecentRedirectWrites Document, string? ETag)> Read()
    {
        try
        {
            var response = await lookUpsContainer.ReadItemAsync<RecentRedirectWrites>(Id, new PartitionKey(Id));
            return (response.Resource, response.ETag);
        }
        catch (CosmosException ex) when (ex.StatusCode == HttpStatusCode.NotFound)
        {
            return (new RecentRedirectWrites(), null);
        }
    }
}
