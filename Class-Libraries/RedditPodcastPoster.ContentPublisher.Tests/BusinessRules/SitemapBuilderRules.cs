using System.Xml.Linq;
using FluentAssertions;
using RedditPodcastPoster.ContentPublisher.Builders;
using RedditPodcastPoster.Models.Podcasts;

namespace RedditPodcastPoster.ContentPublisher.Tests.BusinessRules;

public class SitemapBuilderRules
{
    private const string Origin = "https://cultpodcasts.com";
    private static readonly XNamespace Ns = "http://www.sitemaps.org/schemas/sitemap/0.9";

    private static readonly DateTime Released = DateTime.UtcNow.Date.AddDays(-7);

    private static Podcast Pod(string name, DateTime? latest = null, bool? removed = null) =>
        new() { Id = Guid.NewGuid(), Name = name, LatestReleased = latest ?? Released, Removed = removed };

    private static string[] Locs(SitemapFile file) =>
        XDocument.Parse(file.Xml).Descendants(Ns + "loc").Select(e => e.Value).ToArray();

    private static string[] AllHubLocs(SitemapFiles files) => files.Chunks.SelectMany(Locs).ToArray();

    [Fact(DisplayName =
        "The sitemap lists only podcast hub pages: no item page and no TV, film, news or subject hub, because the sitemap carries no metadata of those types ahead of D1 search.")]
    public void PodcastHubsOnly()
    {
        // Arrange
        var parameters = typeof(SitemapBuilder).GetMethod(nameof(SitemapBuilder.Build))!.GetParameters();
        var dependencies = typeof(ContentPublisher.Publishers.SitemapPublisher).GetConstructors().Single().GetParameters();

        // Act
        var files = SitemapBuilder.Build([Pod("Cult Pod")], Origin);

        // Assert
        AllHubLocs(files).Should().Equal("https://cultpodcasts.com/podcast/Cult%20Pod");
        files.HubCount.Should().Be(1);
        parameters.Select(p => p.ParameterType).Should().NotContain(t => t.ToString().Contains("News") ||
            t.ToString().Contains("TvShow") || t.ToString().Contains("Film"));
        dependencies.Select(p => p.ParameterType.Name).Should().NotContain(n =>
            n.Contains("News") || n.Contains("TvShow") || n.Contains("Film"));
    }
    [Fact(DisplayName = "A removed podcast or a podcast with no latest release is never listed.")]
    public void RemovedAndEmptyHubsExcluded()
    {
        // Arrange
        var emptyPodcast = Pod("Empty Pod");
        emptyPodcast.LatestReleased = null;

        // Act
        var files = SitemapBuilder.Build([Pod("Kept Pod"), Pod("Removed Pod", removed: true), emptyPodcast], Origin);

        // Assert
        AllHubLocs(files).Should().Equal("https://cultpodcasts.com/podcast/Kept%20Pod");
    }
    [Fact(DisplayName =
        "Names with spaces, unicode, ampersands and apostrophes are percent-encoded like the site's encodeURIComponent and XML-escaped, and the XML is well formed.")]
    public void NamesEncodedAndEscaped()
    {
        // Arrange
        var podcasts = new[] { Pod("Café Östlund (Live)!"), Pod("Tom & Jerry's <Pod>") };

        // Act
        var files = SitemapBuilder.Build(podcasts, Origin);

        // Assert
        var expected = new[]
        {
            "https://cultpodcasts.com/podcast/Caf%C3%A9%20%C3%96stlund%20(Live)!",
            "https://cultpodcasts.com/podcast/Tom%20%26%20Jerry's%20%3CPod%3E"
        };
        AllHubLocs(files).Should().BeEquivalentTo(expected); // parsed by an XML parser: well formed
        files.Chunks[0].Xml.Should().NotContain("&20").And.Contain("%26");
        files.Chunks[0].Xml.Should().NotContain("<Pod>");
    }
    [Fact(DisplayName =
        "A podcast hub URL is built from the trimmed name, byte-identical to the site's own podcast links (the website trims podcastName in catalogue-links.ts and RPP trims the slug before PlayablePath).")]
    public void PodcastNameTrimmedLikeTheSite()
    {
        // Arrange
        var padded = Pod("  Cult Pod \t");

        // Act
        var files = SitemapBuilder.Build([padded], Origin);

        // Assert
        AllHubLocs(files).Should().Equal(
            Origin + RedditPodcastPoster.UrlShortening.Extensions.CatalogueShortId.PodcastHubPath("Cult Pod"));
        AllHubLocs(files).Single().Should().Be("https://cultpodcasts.com/podcast/Cult%20Pod");
    }

    [Fact(DisplayName =
        "lastmod is the podcast's latest release as a UTC date (yyyy-MM-dd), never the generation time, and is omitted from the index when no chunk has one.")]
    public void LastModIsUtcDate()
    {
        // Arrange
        var day = DateTime.UtcNow.Date.AddDays(-30);
        var unspecified = DateTime.SpecifyKind(day, DateTimeKind.Unspecified);
        var lateEvening = DateTime.SpecifyKind(day.AddDays(2).AddHours(23).AddMinutes(30), DateTimeKind.Utc);
        var dayText = day.ToString("yyyy-MM-dd");
        var lateText = day.AddDays(2).ToString("yyyy-MM-dd");

        // Act
        var files = SitemapBuilder.Build([Pod("A", unspecified), Pod("B", lateEvening)], Origin);

        // Assert
        var urls = XDocument.Parse(files.Chunks[0].Xml).Descendants(Ns + "url")
            .ToDictionary(u => u.Element(Ns + "loc")!.Value, u => u.Element(Ns + "lastmod")!.Value);
        urls["https://cultpodcasts.com/podcast/A"].Should().Be(dayText);
        urls["https://cultpodcasts.com/podcast/B"].Should().Be(lateText);
        XDocument.Parse(files.Index.Xml).Descendants(Ns + "lastmod").Single().Value.Should().Be(lateText);
    }

    [Fact(DisplayName =
        "A chunk holds at most the limit of URLs, the index lists exactly the written chunks, and a full chunk does not spill into an extra file.")]
    public void ChunksAtTheLimit()
    {
        // Arrange
        var podcasts = Enumerable.Range(0, 5).Select(i => Pod($"Pod {i}")).ToArray();

        // Act
        var split = SitemapBuilder.Build(podcasts, Origin, maxUrlsPerFile: 2);
        var exact = SitemapBuilder.Build(podcasts.Take(4), Origin, maxUrlsPerFile: 2);

        // Assert
        split.Chunks.Select(c => c.FileName).Should().Equal("sitemap-hubs-1.xml", "sitemap-hubs-2.xml", "sitemap-hubs-3.xml");
        split.Chunks.Select(c => Locs(c).Length).Should().Equal(2, 2, 1);
        Locs(split.Index).Should().Equal(
            "https://cultpodcasts.com/sitemap-hubs-1.xml", "https://cultpodcasts.com/sitemap-hubs-2.xml",
            "https://cultpodcasts.com/sitemap-hubs-3.xml");
        exact.Chunks.Should().HaveCount(2);
        SitemapBuilder.DefaultMaxUrlsPerFile.Should().BeLessThanOrEqualTo(50_000);
    }

    [Fact(DisplayName =
        "The output is deterministic: input order and a rerun do not change a byte, and a hub reached twice is listed once.")]
    public void Deterministic()
    {
        // Arrange
        var pods = new[] { Pod("Zed"), Pod("Alpha"), Pod("Alpha") };

        // Act
        var first = SitemapBuilder.Build(pods, Origin);
        var second = SitemapBuilder.Build(pods.Reverse(), Origin);

        // Assert
        second.Index.Xml.Should().Be(first.Index.Xml);
        second.Chunks.Select(c => c.Xml).Should().Equal(first.Chunks.Select(c => c.Xml));
        AllHubLocs(first).Should().OnlyHaveUniqueItems();
        AllHubLocs(first).Should().Equal(AllHubLocs(first).OrderBy(l => l, StringComparer.Ordinal));
    }

    [Fact(DisplayName = "URLs are absolute on the configured site origin (a trailing slash is tolerated), not a hard-coded host.")]
    public void UsesConfiguredOrigin()
    {
        // Arrange

        // Act
        var files = SitemapBuilder.Build([Pod("A")], "https://staging.example.test/");

        // Assert
        AllHubLocs(files).Should().Equal("https://staging.example.test/podcast/A");
        Locs(files.Index).Should().Equal("https://staging.example.test/sitemap-hubs-1.xml");
    }
}
