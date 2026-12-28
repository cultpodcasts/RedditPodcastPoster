using System.Net;
using System.Text;
using RedditPodcastPoster.OpenGraph.Extractors;
using RedditPodcastPoster.PodcastServices.Abstractions.Exceptions;
using RedditPodcastPoster.PodcastServices.Abstractions.Models;

namespace RedditPodcastPoster.AbcListen.Extractors;

public interface IAbcListenPageMetaDataExtractor
{
    Task<NonPodcastServiceItemMetaData> GetMetaData(Uri url);

    /// <summary>Reads a page fetched elsewhere.</summary>
    Task<NonPodcastServiceItemMetaData> ExtractFromHtml(Uri url, string html);
}

/// <summary>
/// An ABC listen episode page carries Open Graph tags and a JSON-LD <c>PodcastEpisode</c> with its duration,
/// publication date and series.
/// </summary>
public class AbcListenPageMetaDataExtractor(
    IHttpClientFactory httpClientFactory,
    OpenGraphPageMetaDataExtractor openGraphPageMetaDataExtractor
) : IAbcListenPageMetaDataExtractor
{
    public const string Publisher = "ABC listen";

    private const string TitleSuffix = " - " + Publisher;

    public async Task<NonPodcastServiceItemMetaData> GetMetaData(Uri url)
    {
        var client = httpClientFactory.CreateClient(nameof(AbcListenPageMetaDataExtractor));
        using var pageResponse = await client.GetAsync(url);
        if (pageResponse.StatusCode != HttpStatusCode.OK)
        {
            throw new NonPodcastServiceMetaDataExtractionException(url, pageResponse.StatusCode);
        }

        return await ExtractFromHtml(url, await pageResponse.Content.ReadAsStringAsync());
    }

    public async Task<NonPodcastServiceItemMetaData> ExtractFromHtml(Uri url, string html)
    {
        using var page = new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(html, Encoding.UTF8, "text/html")
        };
        var metaData = await openGraphPageMetaDataExtractor.Extract(url, page, Publisher);
        var title = metaData.Title.Trim();
        return title.EndsWith(TitleSuffix, StringComparison.OrdinalIgnoreCase)
            ? metaData with { Title = title[..^TitleSuffix.Length].Trim() }
            : metaData;
    }
}
