using Microsoft.Extensions.Logging;
using RedditPodcastPoster.Models.Podcasts;
using RedditPodcastPoster.PodcastServices.Abstractions.Streaming;

namespace RedditPodcastPoster.UrlSubmission.Services;

/// <summary>
/// <see cref="WbdCatalogueSiblingUrls"/> builds the sibling URL by rule, but the other service does not carry every
/// title, so the page is read before the link is offered. A failed check offers nothing: a later resubmit adds it.
/// </summary>
public sealed class WbdSiblingLinkResolver(
    IHttpClientFactory httpClientFactory,
    ILogger<WbdSiblingLinkResolver> logger) : IWbdSiblingLinkResolver
{
    public async Task<WbdSiblingLink?> Find(StreamingService service, Uri url)
    {
        if (!WbdCatalogueSiblingUrls.TryGet(service, url, out var sibling, out var siblingUrl))
        {
            return null;
        }

        try
        {
            using var client = httpClientFactory.CreateClient(nameof(WbdSiblingLinkResolver));
            using var response = await client.GetAsync(siblingUrl, HttpCompletionOption.ResponseHeadersRead);
            // A redirect to a home or landing page answers 200 but drops the catalogue id.
            var finalPath = response.RequestMessage?.RequestUri?.AbsolutePath ?? siblingUrl.AbsolutePath;
            var catalogueId = siblingUrl.Segments[^1].Trim('/');
            if (response.IsSuccessStatusCode && finalPath.Contains(catalogueId, StringComparison.OrdinalIgnoreCase))
            {
                return new WbdSiblingLink(StreamingServiceWire.ToKey(sibling), siblingUrl);
            }

            logger.LogInformation(
                "Sibling link not stored: '{SiblingUrl}' answered {StatusCode} at path '{FinalPath}'.",
                siblingUrl, (int)response.StatusCode, finalPath);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            logger.LogWarning(ex, "Sibling link not stored: '{SiblingUrl}' could not be checked.", siblingUrl);
        }

        return null;
    }
}
