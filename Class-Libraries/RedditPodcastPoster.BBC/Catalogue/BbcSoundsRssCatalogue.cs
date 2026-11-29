using System.Globalization;
using System.Net;
using System.Xml.Linq;
using Microsoft.Extensions.Logging;
using RedditPodcastPoster.BBC.Clients;
using RedditPodcastPoster.BBC.Matching;

namespace RedditPodcastPoster.BBC.Catalogue;

public class BbcSoundsRssCatalogue(
    IBBCHttpClient bbcHttpClient,
    ILogger<BbcSoundsRssCatalogue> logger) : IBbcSoundsRssCatalogue
{
    private const string GuidPrefix = "urn:bbc:podcast:";
    private const string ProgrammesPathPrefix = "/programmes/";

    public async Task<IReadOnlyList<BbcSoundsRssItem>?> GetItemsAsync(
        string brandPid,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(brandPid))
        {
            return null;
        }

        var pid = brandPid.Trim();
        var feedUrl = new Uri($"https://podcasts.files.bbci.co.uk/{pid}.rss");
        HttpResponseMessage response;
        try
        {
            response = await bbcHttpClient.GetAllowingNotFoundAsync(feedUrl);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex,
                "BBC Sounds RSS fetch failed for brand pid '{BrandPid}' at '{FeedUrl}'.",
                pid,
                feedUrl);
            return null;
        }

        using (response)
        {
            if (response.StatusCode == HttpStatusCode.NotFound)
            {
                logger.LogWarning(
                    "BBC Sounds RSS missing (404) for brand pid '{BrandPid}' at '{FeedUrl}'; skipping Sounds enrich.",
                    pid,
                    feedUrl);
                return null;
            }

            if (!response.IsSuccessStatusCode)
            {
                logger.LogWarning(
                    "BBC Sounds RSS non-success status {StatusCode} for brand pid '{BrandPid}' at '{FeedUrl}'; skipping Sounds enrich.",
                    (int)response.StatusCode,
                    pid,
                    feedUrl);
                return null;
            }

            var xml = await response.Content.ReadAsStringAsync(cancellationToken);
            try
            {
                return ParseItems(xml);
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex,
                    "BBC Sounds RSS parse failed for brand pid '{BrandPid}'.",
                    pid);
                return null;
            }
        }
    }

    public static IReadOnlyList<BbcSoundsRssItem> ParseItems(string xml)
    {
        var document = XDocument.Parse(xml);
        var items = new List<BbcSoundsRssItem>();
        foreach (var item in document.Descendants("item"))
        {
            var title = (string?)item.Element("title");
            if (string.IsNullOrWhiteSpace(title))
            {
                continue;
            }

            var programmePid = TryProgrammePid(item);
            if (string.IsNullOrWhiteSpace(programmePid))
            {
                continue;
            }

            var playUrl = BBCUrlMatcher.TryExpandSoundsPayload(programmePid);
            if (playUrl is null)
            {
                continue;
            }

            var release = TryRelease(item);
            if (release is null)
            {
                continue;
            }

            items.Add(new BbcSoundsRssItem(title.Trim(), release.Value, programmePid, playUrl));
        }

        return items;
    }

    private static string? TryProgrammePid(XElement item)
    {
        var guid = ((string?)item.Element("guid"))?.Trim();
        if (!string.IsNullOrWhiteSpace(guid) &&
            guid.StartsWith(GuidPrefix, StringComparison.OrdinalIgnoreCase))
        {
            var fromGuid = guid[GuidPrefix.Length..].Trim();
            if (!string.IsNullOrWhiteSpace(fromGuid))
            {
                return fromGuid;
            }
        }

        var link = ((string?)item.Element("link"))?.Trim();
        if (string.IsNullOrWhiteSpace(link) ||
            !Uri.TryCreate(link, UriKind.Absolute, out var linkUri))
        {
            return null;
        }

        var path = linkUri.AbsolutePath;
        var idx = path.IndexOf(ProgrammesPathPrefix, StringComparison.OrdinalIgnoreCase);
        if (idx < 0)
        {
            return null;
        }

        var remainder = path[(idx + ProgrammesPathPrefix.Length)..].Trim('/');
        if (string.IsNullOrWhiteSpace(remainder))
        {
            return null;
        }

        var slash = remainder.IndexOf('/');
        return slash < 0 ? remainder : remainder[..slash];
    }

    private static DateTime? TryRelease(XElement item)
    {
        var pubDate = ((string?)item.Element("pubDate"))?.Trim();
        if (string.IsNullOrWhiteSpace(pubDate))
        {
            return null;
        }

        if (DateTimeOffset.TryParse(
                pubDate,
                CultureInfo.InvariantCulture,
                DateTimeStyles.AllowWhiteSpaces,
                out var dto))
        {
            return dto.UtcDateTime;
        }

        return null;
    }
}
