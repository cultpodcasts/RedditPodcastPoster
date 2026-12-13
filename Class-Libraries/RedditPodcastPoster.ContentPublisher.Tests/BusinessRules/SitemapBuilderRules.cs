using System.Xml.Linq;
using FluentAssertions;
using RedditPodcastPoster.ContentPublisher.Builders;
using RedditPodcastPoster.Models.News;
using RedditPodcastPoster.Models.Podcasts;

namespace RedditPodcastPoster.ContentPublisher.Tests.BusinessRules;

public class SitemapBuilderRules
{
    private const string Origin = "https://cultpodcasts.com";
    private static readonly XNamespace Ns = "http://www.sitemaps.org/schemas/sitemap/0.9";

    private static readonly DateTime Released = DateTime.UtcNow.Date.AddDays(-7);

    private static Podcast Pod(string name, DateTime? latest = null, bool? removed = null) =>
        new() { Id = Guid.NewGuid(), Name = name, LatestReleased = latest ?? Released, Removed = removed };

    private static NewsOrganisation Org(string name, DateTime? latest = null, bool? removed = null) =>
        new() { Id = Guid.NewGuid(), Name = name, LatestReleased = latest ?? Released, Removed = removed };

    private static NewsShow Show(NewsOrganisation org, string name, DateTime? latest = null, bool? removed = null) =>
        new() { Id = Guid.NewGuid(), Name = name, NewsOrganisationId = org.Id, LatestReleased = latest ?? Released, Removed = removed };

    private static string[] Locs(SitemapFile file) =>
        XDocument.Parse(file.Xml).Descendants(Ns + "loc").Select(e => e.Value).ToArray();

    private static string[] AllHubLocs(SitemapFiles files) => files.Chunks.SelectMany(Locs).ToArray();

    [Fact(DisplayName =
        "The sitemap lists only the organisation, show and podcast hub pages: no item page, no TV, film or subject hub.")]
    public void HubsOnly()
    {
        // Arrange
        var org = Org("BBC News");

        // Act
        var files = SitemapBuilder.Build([Pod("Cult Pod")], [org], [Show(org, "Panorama")], Origin);

        // Assert
        AllHubLocs(files).Should().BeEquivalentTo(
            "https://cultpodcasts.com/podcast/Cult%20Pod",
            "https://cultpodcasts.com/news/BBC%20News",
            "https://cultpodcasts.com/news/BBC%20News/Panorama");
        files.HubCount.Should().Be(3);
    }

    [Fact(DisplayName =
        "A removed podcast, organisation or show, a parent with no latest release, and a show of a removed or missing organisation are never listed.")]
    public void RemovedAndEmptyHubsExcluded()
    {
        // Arrange
        var live = Org("Live Org");
        var removedOrg = Org("Gone Org", removed: true);
        var orphanOrg = Org("Orphan Parent");
        var emptyShowParent = Org("Empty Parent");
        var emptyOrg = Org("Empty Org");
        emptyOrg.LatestReleased = null;
        var emptyPodcast = Pod("Empty Pod");
        emptyPodcast.LatestReleased = null;
        var emptyShow = Show(emptyShowParent, "Empty Show");
        emptyShow.LatestReleased = null;

        // Act
        var files = SitemapBuilder.Build(
            [Pod("Kept Pod"), Pod("Removed Pod", removed: true), emptyPodcast],
            [live, removedOrg, emptyOrg, emptyShowParent],
            [
                Show(live, "Kept Show"), Show(live, "Removed Show", removed: true), Show(removedOrg, "Under Removed Org"),
                Show(orphanOrg, "Under Missing Org"), emptyShow
            ],
            Origin);

        // Assert
        AllHubLocs(files).Should().BeEquivalentTo(
            "https://cultpodcasts.com/podcast/Kept%20Pod",
            "https://cultpodcasts.com/news/Live%20Org",
            "https://cultpodcasts.com/news/Empty%20Parent",
            "https://cultpodcasts.com/news/Live%20Org/Kept%20Show");
    }

    [Fact(DisplayName =
        "Names with spaces, unicode, ampersands and apostrophes are percent-encoded like the site's encodeURIComponent and XML-escaped, and the XML is well formed.")]
    public void NamesEncodedAndEscaped()
    {
        // Arrange
        var org = Org("Tom & Jerry's <News>");

        // Act
        var files = SitemapBuilder.Build([Pod("Café Östlund (Live)!")], [org], [Show(org, "Série & Co")], Origin);

        // Assert
        var expected = new[]
        {
            "https://cultpodcasts.com/podcast/Caf%C3%A9%20%C3%96stlund%20(Live)!",
            "https://cultpodcasts.com/news/Tom%20%26%20Jerry's%20%3CNews%3E",
            "https://cultpodcasts.com/news/Tom%20%26%20Jerry's%20%3CNews%3E/S%C3%A9rie%20%26%20Co"
        };
        AllHubLocs(files).Should().BeEquivalentTo(expected); // parsed by an XML parser: well formed
        files.Chunks[0].Xml.Should().NotContain("&20").And.Contain("%26");
        files.Chunks[0].Xml.Should().NotContain("<News>");
    }

    [Fact(DisplayName =
        "A podcast hub URL is built from the trimmed name, byte-identical to the site's own podcast links (the website trims podcastName in catalogue-links.ts and RPP trims the slug before PlayablePath).")]
    public void PodcastNameTrimmedLikeTheSite()
    {
        // Arrange
        var padded = Pod("  Cult Pod \t");

        // Act
        var files = SitemapBuilder.Build([padded], [], [], Origin);

        // Assert
        AllHubLocs(files).Should().Equal(
            Origin + RedditPodcastPoster.UrlShortening.Extensions.CatalogueShortId.PodcastHubPath("Cult Pod"));
        AllHubLocs(files).Single().Should().Be("https://cultpodcasts.com/podcast/Cult%20Pod");
    }

    [Fact(DisplayName =
        "lastmod is the parent's latest release as a UTC date (yyyy-MM-dd), never the generation time, and is omitted from the index when no chunk has one.")]
    public void LastModIsUtcDate()
    {
        // Arrange
        var day = DateTime.UtcNow.Date.AddDays(-30);
        var unspecified = DateTime.SpecifyKind(day, DateTimeKind.Unspecified);
        var lateEvening = DateTime.SpecifyKind(day.AddDays(2).AddHours(23).AddMinutes(30), DateTimeKind.Utc);
        var dayText = day.ToString("yyyy-MM-dd");
        var lateText = day.AddDays(2).ToString("yyyy-MM-dd");

        // Act
        var files = SitemapBuilder.Build([Pod("A", unspecified), Pod("B", lateEvening)], [], [], Origin);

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
        var split = SitemapBuilder.Build(podcasts, [], [], Origin, maxUrlsPerFile: 2);
        var exact = SitemapBuilder.Build(podcasts.Take(4), [], [], Origin, maxUrlsPerFile: 2);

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
        var org = Org("Org");
        var pods = new[] { Pod("Zed"), Pod("Alpha"), Pod("Alpha") };

        // Act
        var first = SitemapBuilder.Build(pods, [org], [Show(org, "S")], Origin);
        var second = SitemapBuilder.Build(pods.Reverse(), [org], [Show(org, "S")], Origin);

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
        var files = SitemapBuilder.Build([Pod("A")], [], [], "https://staging.example.test/");

        // Assert
        AllHubLocs(files).Should().Equal("https://staging.example.test/podcast/A");
        Locs(files.Index).Should().Equal("https://staging.example.test/sitemap-hubs-1.xml");
    }
}
