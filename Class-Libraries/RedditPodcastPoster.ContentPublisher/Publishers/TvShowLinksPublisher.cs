using System.Text.Json;
using System.Text.Json.Serialization;
using Amazon.S3;
using Amazon.S3.Model;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using RedditPodcastPoster.ContentPublisher.Configuration;
using RedditPodcastPoster.ContentPublisher.Models;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;

namespace RedditPodcastPoster.ContentPublisher.Publishers;

public class TvShowLinksPublisher(
    IAmazonS3 client,
    IOptions<ContentOptions> contentOptions,
    ITvShowRepository tvShowRepository,
    ILogger<TvShowLinksPublisher> logger) : ITvShowLinksPublisher
{
    private static readonly JsonSerializerOptions JsonSerializerOptions = new()
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private readonly ContentOptions _contentOptions = contentOptions.Value;

    public async Task<bool> PublishTvShowLinks(CancellationToken cancellationToken = default)
    {
        try
        {
            var shows = new List<TvShowLinksEntry>();
            await foreach (var show in tvShowRepository.GetAll().WithCancellation(cancellationToken))
            {
                if (show.IsRemoved() || string.IsNullOrWhiteSpace(show.Name))
                {
                    continue;
                }

                var urls = new SortedDictionary<string, string>(StringComparer.Ordinal);
                foreach (var (key, link) in show.Services ?? [])
                {
                    // http(s) only, whatever wrote the document: these become links on a public page.
                    if (link?.Url is { IsAbsoluteUri: true } url &&
                        (url.Scheme == Uri.UriSchemeHttps || url.Scheme == Uri.UriSchemeHttp))
                    {
                        urls[key] = url.AbsoluteUri;
                    }
                }

                if (urls.Count > 0)
                {
                    shows.Add(new TvShowLinksEntry(show.Name.Trim(), urls));
                }
            }

            var request = new PutObjectRequest
            {
                BucketName = _contentOptions.BucketName,
                Key = _contentOptions.TvShowLinksKey,
                ContentBody = JsonSerializer.Serialize(
                    new TvShowLinks(shows.OrderBy(x => x.Name, StringComparer.Ordinal).ToArray()),
                    JsonSerializerOptions),
                ContentType = "application/json",
                DisablePayloadSigning = true
            };

            await client.PutObjectAsync(request, cancellationToken);
            logger.LogInformation("Completed '{MethodName}'. Published watch links of {ShowCount} TV shows to '{Key}'.",
                nameof(PublishTvShowLinks), shows.Count, _contentOptions.TvShowLinksKey);
            return true;
        }
        catch (Exception ex)
        {
            logger.LogError(ex,
                "{MethodName} - Failed to publish TV show links to R2. BucketName: '{BucketName}', Key: '{Key}'.",
                nameof(PublishTvShowLinks), _contentOptions.BucketName, _contentOptions.TvShowLinksKey);
            return false;
        }
    }
}
