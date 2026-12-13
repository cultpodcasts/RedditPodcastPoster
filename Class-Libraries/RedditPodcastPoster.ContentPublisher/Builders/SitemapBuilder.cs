using System.Text;
using System.Xml;
using RedditPodcastPoster.Models.News;
using RedditPodcastPoster.Models.Podcasts;
using RedditPodcastPoster.Models.Serialization;
using RedditPodcastPoster.UrlShortening.Extensions;

namespace RedditPodcastPoster.ContentPublisher.Builders;

/// <summary>One generated sitemap file: its file name (under the sitemap prefix) and its XML.</summary>
public sealed record SitemapFile(string FileName, string Xml);

/// <summary>The generated sitemap: the index plus the hub chunks. <see cref="HubCount"/> is the number of listed URLs.</summary>
public sealed record SitemapFiles(SitemapFile Index, IReadOnlyList<SitemapFile> Chunks, int HubCount);

/// <summary>
/// Builds the hubs-only sitemap (#1771): the site's organisation (<c>/news/{org}</c>), news show
/// (<c>/news/{org}/{show}</c>) and podcast (<c>/podcast/{name}</c>) hub pages, nothing else (no item pages, no TV, film or
/// subject hubs). A parent is listed only when it is not removed and has a <c>latestReleased</c> (an empty hub is not
/// worth a crawl); a show is also dropped when its organisation is removed or missing. Output is deterministic: URLs are
/// ordered ordinally by <c>loc</c>, <c>lastmod</c> is the parent's latest release as a UTC date (never the generation time),
/// so an unchanged catalogue gives byte-identical files.
/// </summary>
public static class SitemapBuilder
{
    /// <summary>Well under the sitemaps.org limits (50,000 URLs and 50 MB uncompressed per file).</summary>
    public const int DefaultMaxUrlsPerFile = 10_000;

    public const string IndexFileName = "sitemap.xml";
    public const string ChunkFilePrefix = "sitemap-hubs-";
    public const string ChunkFileSuffix = ".xml";
    private const string Namespace = "http://www.sitemaps.org/schemas/sitemap/0.9";

    public static string ChunkFileName(int number) => $"{ChunkFilePrefix}{number}{ChunkFileSuffix}";

    public static SitemapFiles Build(
        IEnumerable<Podcast> podcasts,
        IEnumerable<NewsOrganisation> newsOrganisations,
        IEnumerable<NewsShow> newsShows,
        string siteOrigin,
        int maxUrlsPerFile = DefaultMaxUrlsPerFile)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(siteOrigin);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxUrlsPerFile, 1);
        var origin = siteOrigin.Trim().TrimEnd('/');

        var hubs = new Dictionary<string, DateOnly?>(StringComparer.Ordinal);

        void Add(string path, DateTime? latestReleased)
        {
            var loc = origin + path;
            DateOnly? lastMod = latestReleased.HasValue
                ? DateOnly.FromDateTime(UtcDateTimes.ToUtc(latestReleased.Value))
                : null;
            if (!hubs.TryGetValue(loc, out var existing) || (lastMod.HasValue && (!existing.HasValue || lastMod > existing)))
            {
                hubs[loc] = lastMod;
            }
        }

        foreach (var podcast in podcasts)
        {
            if (IsListable(podcast.Removed, podcast.Name, podcast.LatestReleased))
            {
                Add(CatalogueShortId.PodcastHubPath(podcast.Name.Trim()), podcast.LatestReleased);
            }
        }

        var liveOrganisations = new Dictionary<Guid, NewsOrganisation>();
        foreach (var organisation in newsOrganisations)
        {
            if (organisation.Removed == true || string.IsNullOrWhiteSpace(organisation.Name))
            {
                continue;
            }

            liveOrganisations[organisation.Id] = organisation;
            if (organisation.LatestReleased.HasValue)
            {
                Add(CatalogueShortId.NewsOrganisationHubPath(organisation.Name.Trim()), organisation.LatestReleased);
            }
        }

        foreach (var show in newsShows)
        {
            if (IsListable(show.Removed, show.Name, show.LatestReleased) &&
                liveOrganisations.TryGetValue(show.NewsOrganisationId, out var owner))
            {
                Add(CatalogueShortId.NewsShowHubPath(owner.Name.Trim(), show.Name.Trim()), show.LatestReleased);
            }
        }

        var ordered = hubs.OrderBy(h => h.Key, StringComparer.Ordinal).ToArray();
        var chunks = new List<SitemapFile>();
        var chunkLastMods = new List<DateOnly?>();
        for (var i = 0; i * maxUrlsPerFile < ordered.Length; i++)
        {
            var slice = ordered.Skip(i * maxUrlsPerFile).Take(maxUrlsPerFile).ToArray();
            chunks.Add(new SitemapFile(ChunkFileName(i + 1), WriteUrlSet(slice)));
            chunkLastMods.Add(slice.Select(s => s.Value).Where(d => d.HasValue).DefaultIfEmpty().Max());
        }

        var index = new SitemapFile(IndexFileName, WriteIndex(origin, chunks, chunkLastMods));
        return new SitemapFiles(index, chunks, ordered.Length);
    }

    private static bool IsListable(bool? removed, string? name, DateTime? latestReleased) =>
        removed != true && !string.IsNullOrWhiteSpace(name) && latestReleased.HasValue;

    private static string WriteUrlSet(IEnumerable<KeyValuePair<string, DateOnly?>> urls) =>
        Write(w =>
        {
            w.WriteStartElement("urlset", Namespace);
            foreach (var (loc, lastMod) in urls)
            {
                w.WriteStartElement("url");
                w.WriteElementString("loc", loc);
                if (lastMod.HasValue)
                {
                    w.WriteElementString("lastmod", FormatDate(lastMod.Value));
                }

                w.WriteEndElement();
            }

            w.WriteEndElement();
        });

    private static string WriteIndex(string origin, IReadOnlyList<SitemapFile> chunks, IReadOnlyList<DateOnly?> lastMods) =>
        Write(w =>
        {
            w.WriteStartElement("sitemapindex", Namespace);
            for (var i = 0; i < chunks.Count; i++)
            {
                w.WriteStartElement("sitemap");
                w.WriteElementString("loc", $"{origin}/{chunks[i].FileName}");
                if (lastMods[i].HasValue)
                {
                    w.WriteElementString("lastmod", FormatDate(lastMods[i]!.Value));
                }

                w.WriteEndElement();
            }

            w.WriteEndElement();
        });

    /// <summary>W3C date (date-only, UTC): a date-only release stays on its date (AGENTS.md UTC rule).</summary>
    private static string FormatDate(DateOnly date) => date.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);

    private static string Write(Action<XmlWriter> body)
    {
        var settings = new XmlWriterSettings
        {
            Encoding = new UTF8Encoding(false),
            Indent = true,
            IndentChars = "  ",
            NewLineChars = "\n",
            NewLineHandling = NewLineHandling.Replace
        };
        using var stream = new MemoryStream();
        using (var writer = XmlWriter.Create(stream, settings))
        {
            writer.WriteStartDocument();
            body(writer);
            writer.WriteEndDocument();
        }

        return new UTF8Encoding(false).GetString(stream.ToArray());
    }
}
