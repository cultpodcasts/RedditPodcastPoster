using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Amazon.S3;
using Amazon.S3.Model;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using RedditPodcastPoster.ContentPublisher.Builders;
using RedditPodcastPoster.ContentPublisher.Configuration;
using RedditPodcastPoster.Models.News;
using RedditPodcastPoster.Models.Podcasts;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;

namespace RedditPodcastPoster.ContentPublisher.Publishers;

/// <summary>
/// Weekly hubs-only sitemap publisher (#1771). Writes <c>{prefix}/sitemap-hubs-{n}.xml</c> chunks first and the
/// <c>{prefix}/sitemap.xml</c> index last (the index only ever lists chunks that exist), then deletes
/// stale chunk files under the prefix. See docs/sitemap.md.
/// </summary>
public class SitemapPublisher(
    IAmazonS3 client,
    IOptions<ContentOptions> contentOptions,
    IPodcastRepository podcastRepository,
    INewsOrganisationRepository newsOrganisationRepository,
    INewsShowRepository newsShowRepository,
    ILogger<SitemapPublisher> logger) : ISitemapPublisher
{
    private static readonly Regex ChunkKeyName =
        new($"^{Regex.Escape(SitemapBuilder.ChunkFilePrefix)}\\d+{Regex.Escape(SitemapBuilder.ChunkFileSuffix)}$",
            RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

    private readonly ContentOptions _contentOptions = contentOptions.Value;

    public async Task PublishSitemap(CancellationToken cancellationToken = default)
    {
        try
        {
            var prefix = NormalisePrefix(_contentOptions.SitemapKeyPrefix);
            var podcasts = await ToList(podcastRepository.GetAll(), cancellationToken);
            var organisations = await ToList(newsOrganisationRepository.GetAll(), cancellationToken);
            var shows = await ToList(newsShowRepository.GetAll(), cancellationToken);

            var sitemap = SitemapBuilder.Build(podcasts, organisations, shows, _contentOptions.SitemapSiteOrigin);
            if (sitemap.HubCount == 0)
            {
                throw new InvalidOperationException(
                    "The sitemap has no hubs; refusing to publish so a failed or partial read cannot wipe the live sitemap.");
            }

            var existing = await ListEtags(prefix, cancellationToken);
            var written = 0;
            var skipped = 0;
            foreach (var file in sitemap.Chunks.Append(sitemap.Index))
            {
                if (await PutIfChanged(prefix, file, existing, cancellationToken))
                {
                    written++;
                }
                else
                {
                    skipped++;
                }
            }

            var current = sitemap.Chunks.Select(c => $"{prefix}/{c.FileName}").ToHashSet(StringComparer.Ordinal);
            var stale = existing.Keys
                .Where(key => IsChunkKeyUnder(prefix, key) && !current.Contains(key))
                .OrderBy(key => key, StringComparer.Ordinal)
                .ToArray();
            foreach (var key in stale)
            {
                await client.DeleteObjectAsync(
                    new DeleteObjectRequest { BucketName = _contentOptions.BucketName, Key = key }, cancellationToken);
            }

            logger.LogInformation(
                "Completed '{MethodName}'. Published {HubCount} hubs in {ChunkCount} chunk(s) under '{Prefix}/'. Files written: {Written}, unchanged: {Skipped}, stale deleted: {Deleted}.",
                nameof(PublishSitemap), sitemap.HubCount, sitemap.Chunks.Count, prefix, written, skipped, stale.Length);
        }
        catch (Exception ex)
        {
            logger.LogError(ex,
                "{MethodName} - Failed to publish the sitemap to R2. BucketName: '{BucketName}', Prefix: '{Prefix}'.",
                nameof(PublishSitemap), _contentOptions.BucketName, _contentOptions.SitemapKeyPrefix);
            throw;
        }
    }

    /// <summary>A blank prefix would scope stale deletion to the whole bucket, so it is refused.</summary>
    internal static string NormalisePrefix(string? prefix)
    {
        var trimmed = prefix?.Trim().Trim('/') ?? string.Empty;
        if (trimmed.Length == 0)
        {
            throw new InvalidOperationException("content:SitemapKeyPrefix must not be blank.");
        }

        return trimmed;
    }

    internal static bool IsChunkKeyUnder(string prefix, string key)
    {
        var folder = prefix + "/";
        return key.StartsWith(folder, StringComparison.Ordinal) &&
               ChunkKeyName.IsMatch(key[folder.Length..]);
    }

    private async Task<bool> PutIfChanged(
        string prefix, SitemapFile file, Dictionary<string, string> existing, CancellationToken cancellationToken)
    {
        var key = $"{prefix}/{file.FileName}";
        var bytes = new UTF8Encoding(false).GetBytes(file.Xml);
        var md5 = Convert.ToHexStringLower(MD5.HashData(bytes));
        if (existing.TryGetValue(key, out var etag) && string.Equals(etag, md5, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        await client.PutObjectAsync(new PutObjectRequest
        {
            BucketName = _contentOptions.BucketName,
            Key = key,
            InputStream = new MemoryStream(bytes),
            ContentType = "application/xml; charset=utf-8",
            DisablePayloadSigning = true
        }, cancellationToken);
        return true;
    }

    /// <summary>Key to unquoted ETag for every object under the prefix (R2 ETags are the MD5 for a single-part upload).</summary>
    private async Task<Dictionary<string, string>> ListEtags(string prefix, CancellationToken cancellationToken)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        string? token = null;
        do
        {
            var response = await client.ListObjectsV2Async(new ListObjectsV2Request
            {
                BucketName = _contentOptions.BucketName,
                Prefix = prefix + "/",
                ContinuationToken = token
            }, cancellationToken);
            foreach (var o in response.S3Objects ?? [])
            {
                result[o.Key] = (o.ETag ?? string.Empty).Trim('"');
            }

            token = response.IsTruncated == true ? response.NextContinuationToken : null;
        } while (token != null);

        return result;
    }

    private static async Task<List<T>> ToList<T>(IAsyncEnumerable<T> source, CancellationToken cancellationToken)
    {
        var items = new List<T>();
        await foreach (var item in source.WithCancellation(cancellationToken))
        {
            items.Add(item);
        }

        return items;
    }
}
