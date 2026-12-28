using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using RedditPodcastPoster.Cloudflare.Clients;
using RedditPodcastPoster.Cloudflare.Models;
using RedditPodcastPoster.CloudflareRedirect.Configuration;
using RedditPodcastPoster.CloudflareRedirect.Models;

namespace RedditPodcastPoster.CloudflareRedirect.Services;

public class RedirectService(
    IKVClient kVClient,
    IOptions<RedirectOptions> redirectOptions,
    ILogger<RedirectService> logger) : IRedirectService
{
    private readonly RedirectOptions _redirectOptions = redirectOptions.Value;

    public async Task<bool> CreatePodcastRedirect(PodcastRedirect podcastRedirect)
    {
        if (await IsPodcastRedirectSafe(podcastRedirect))
        {
            var record = new KVRecord()
            {
                Key = podcastRedirect.OldPodcastName,
                Value = podcastRedirect.NewPodcastName
            };
            var result = await kVClient.Write(record, _redirectOptions.KVRedirectNamespaceId);
            if (!result.Success)
            {
                throw new InvalidOperationException(
                    $"Failed to write podcast-redirect '{podcastRedirect.OldPodcastName}'.");
            }

            return true;
        }
        else
        {
            logger.LogError(
                "Unable to create podcast-redirect. Redirect considered unsafe. '{PodcastRedirectOldPodcastName}' -> '{PodcastRedirectNewPodcastName}'.", podcastRedirect.OldPodcastName, podcastRedirect.NewPodcastName);
        }
        return false;
    }

    public async Task<bool> RemovePodcastRedirect(PodcastRedirect podcastRedirect)
    {
        var value = await kVClient.Read(podcastRedirect.OldPodcastName, _redirectOptions.KVRedirectNamespaceId);
        if (!string.Equals(value, podcastRedirect.NewPodcastName, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        var result = await kVClient.Delete(podcastRedirect.OldPodcastName, _redirectOptions.KVRedirectNamespaceId);
        return result.Success;
    }

    public async Task<bool> CreateCatalogueRedirect(CatalogueRedirect redirect)
    {
        if (!await IsCatalogueRedirectSafe(redirect))
        {
            return false;
        }

        var result = await kVClient.Write(new KVRecord { Key = redirect.Key, Value = redirect.NewName },
            _redirectOptions.KVRedirectNamespaceId);
        if (!result.Success)
        {
            throw new InvalidOperationException($"Failed to write catalogue-redirect '{redirect.Key}'.");
        }

        return true;
    }

    public async Task<bool> IsCatalogueRedirectSafe(CatalogueRedirect redirect)
    {
        // Same rule as the podcast IsSafe: refuse when a redirect already starts at the new name (a loop).
        if (await FindRedirectByKey(redirect.NewKey) != null)
        {
            logger.LogError(
                "Unable to create catalogue-redirect. Redirect considered unsafe. '{OldKey}' -> '{NewName}'.",
                redirect.Key, redirect.NewName);
            return false;
        }

        return true;
    }

    public Task<LiveCatalogueRedirect?> FindLiveCatalogueRedirect(CatalogueRedirectKind kind, string name) =>
        FindRedirectByKey(CatalogueRedirect.KeyFor(kind, name));

    /// <summary>
    /// The one place a "is this key a live redirect source" read is made, so the rename loop guard and the create guard
    /// cannot drift. Keys are compared ignoring case (invariant lower-casing), as the podcast guard does. Throws when
    /// the KV read fails or returns null.
    /// </summary>
    private async Task<LiveCatalogueRedirect?> FindRedirectByKey(string key)
    {
        var redirects = await kVClient.GetAll(_redirectOptions.KVRedirectNamespaceId);
        if (redirects == null)
        {
            throw new InvalidOperationException("Null response when requesting all keys");
        }

        var keyLower = key.ToLowerInvariant();
        foreach (var (existingKey, value) in redirects)
        {
            if (existingKey.ToLowerInvariant() == keyLower)
            {
                return new LiveCatalogueRedirect(existingKey, value);
            }
        }

        return null;
    }

    public async Task<IReadOnlyList<string>> RepointTvRedirects(CatalogueRedirect moved)
    {
        if (moved.Kind != CatalogueRedirectKind.TvShowToNewsShow)
        {
            throw new ArgumentException("Only a TV show moved to a news show repoints tv redirects.", nameof(moved));
        }

        var redirects = await kVClient.GetAll(_redirectOptions.KVRedirectNamespaceId);
        if (redirects == null)
        {
            throw new InvalidOperationException("Null response when requesting all keys");
        }

        // Fixed point over one snapshot: a key joins when its value names the old TV show or a key already joined (a
        // longer chain tv/X -> A -> B). Each key joins once, so the pass is bounded by the snapshot size and a cycle
        // cannot spin. Inherited limits (see IRedirectService): GetAll has no cursor handling and the bulk write is one
        // call against KV's 10,000-pair cap, both far above the size of this namespace.
        var tvPrefix = CatalogueRedirect.KeyFor(CatalogueRedirectKind.TvShow, string.Empty);
        var names = new HashSet<string>([moved.OldName], StringComparer.OrdinalIgnoreCase);
        var joined = new HashSet<string>(StringComparer.Ordinal);
        var stale = new List<KVRecord>();
        bool grew;
        do
        {
            grew = false;
            foreach (var (key, value) in redirects)
            {
                if (!key.StartsWith(tvPrefix, StringComparison.Ordinal) ||
                    string.Equals(key, moved.Key, StringComparison.Ordinal) ||
                    !names.Contains(value) ||
                    string.Equals(key[tvPrefix.Length..], value, StringComparison.OrdinalIgnoreCase) ||
                    !joined.Add(key))
                {
                    continue;
                }

                stale.Add(new KVRecord { Key = key, Value = moved.NewName });
                names.Add(key[tvPrefix.Length..]);
                grew = true;
            }
        } while (grew);

        if (stale.Count == 0)
        {
            return [];
        }

        var result = await kVClient.Write(stale, _redirectOptions.KVRedirectNamespaceId);
        if (!result.Success)
        {
            throw new InvalidOperationException(
                $"Failed to repoint {stale.Count} tv redirect(s) to '{moved.NewName}'.");
        }

        logger.LogInformation(
            "Repointed {Count} tv redirect(s) from '{OldName}' to '{NewName}': {Keys}.",
            stale.Count, moved.OldName, moved.NewName, string.Join(", ", stale.Select(record => record.Key)));
        return stale.Select(record => record.Key).ToList();
    }

    public async Task<bool> IsPodcastRedirectSafe(PodcastRedirect podcastRedirect)
    {
        var allRedirects = await GetAllPodcastRedirects();
        var newLower = podcastRedirect.NewPodcastName.ToLowerInvariant();
        var oldLower = podcastRedirect.OldPodcastName.ToLowerInvariant();

        var chainElements = allRedirects.Where(x =>
            x.NewPodcastName.ToLowerInvariant() == newLower ||
            x.NewPodcastName.ToLowerInvariant() == oldLower ||
            x.OldPodcastName.ToLowerInvariant() == newLower ||
            x.OldPodcastName.ToLowerInvariant() == oldLower);

        if (chainElements.Any(x => x.OldPodcastName.ToLowerInvariant() == newLower))
        {
            return false;
        }

        return true;
    }

    private async Task<List<PodcastRedirect>> GetAllPodcastRedirects()
    {
        var redirects = await kVClient.GetAll(_redirectOptions.KVRedirectNamespaceId);
        if (redirects == null)
        {
            throw new InvalidOperationException($"Null response when requesting all keys");
        }
        return redirects.Select(x => new PodcastRedirect(x.Key, x.Value)).ToList();
    }
}
