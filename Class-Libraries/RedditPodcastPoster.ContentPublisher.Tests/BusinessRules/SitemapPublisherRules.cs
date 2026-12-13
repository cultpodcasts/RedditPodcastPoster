using System.Security.Cryptography;
using System.Text;
using Amazon.S3;
using Amazon.S3.Model;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using RedditPodcastPoster.ContentPublisher.Builders;
using RedditPodcastPoster.ContentPublisher.Configuration;
using RedditPodcastPoster.ContentPublisher.Publishers;
using RedditPodcastPoster.Models.News;
using RedditPodcastPoster.Models.Podcasts;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;

namespace RedditPodcastPoster.ContentPublisher.Tests.BusinessRules;

public class SitemapPublisherRules
{
    private readonly Mock<IAmazonS3> _s3 = new();
    private readonly Mock<IPodcastRepository> _podcasts = new();
    private readonly Mock<INewsOrganisationRepository> _organisations = new();
    private readonly Mock<INewsShowRepository> _shows = new();
    private readonly List<PutObjectRequest> _puts = [];
    private readonly List<string> _putBodies = [];
    private readonly List<string> _deleted = [];
    private readonly List<S3Object> _existing = [];
    private Podcast[] _podcastData = [new Podcast { Id = Guid.NewGuid(), Name = "Pod", LatestReleased = DateTime.UtcNow.Date.AddDays(-10) }];
    private string _prefix = "sitemap";

    public SitemapPublisherRules()
    {
        _podcasts.Setup(r => r.GetAll()).Returns(() => _podcastData.ToAsyncEnumerable());
        _organisations.Setup(r => r.GetAll()).Returns(() => Array.Empty<NewsOrganisation>().ToAsyncEnumerable());
        _shows.Setup(r => r.GetAll()).Returns(() => Array.Empty<NewsShow>().ToAsyncEnumerable());
        _s3.Setup(c => c.ListObjectsV2Async(It.IsAny<ListObjectsV2Request>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((ListObjectsV2Request r, CancellationToken _) => new ListObjectsV2Response
            {
                S3Objects = _existing.Where(o => o.Key.StartsWith(r.Prefix, StringComparison.Ordinal)).ToList()
            });
        _s3.Setup(c => c.PutObjectAsync(It.IsAny<PutObjectRequest>(), It.IsAny<CancellationToken>()))
            .Callback((PutObjectRequest r, CancellationToken _) =>
            {
                _puts.Add(r);
                using var reader = new StreamReader(r.InputStream, Encoding.UTF8, leaveOpen: true);
                _putBodies.Add(reader.ReadToEnd());
                r.InputStream.Position = 0;
            })
            .ReturnsAsync(new PutObjectResponse());
        _s3.Setup(c => c.DeleteObjectAsync(It.IsAny<DeleteObjectRequest>(), It.IsAny<CancellationToken>()))
            .Callback((DeleteObjectRequest r, CancellationToken _) => _deleted.Add(r.Key))
            .ReturnsAsync(new DeleteObjectResponse());
    }

    private SitemapPublisher Create() => new(
        _s3.Object,
        Options.Create(new ContentOptions
        {
            BucketName = "content", HomepageKey = "h", PreProcessedHomepageKey = "p", SubjectsKey = "s", PeopleKey = "pe",
            FlairsKey = "f", LanguagesKey = "l", DiscoveryInfoKey = "d", SearchSuggestionsKey = "ss",
            SitemapKeyPrefix = _prefix
        }),
        _podcasts.Object, _organisations.Object, _shows.Object, NullLogger<SitemapPublisher>.Instance);

    private static S3Object Obj(string key, string body = "x") => new()
    {
        Key = key,
        ETag = "\"" + Convert.ToHexStringLower(MD5.HashData(Encoding.UTF8.GetBytes(body))) + "\""
    };

    [Fact(DisplayName =
        "The chunks are written before the index under the sitemap prefix as XML, so the index never lists a chunk that does not exist yet.")]
    public async Task WritesChunksThenIndex()
    {
        // Arrange

        // Act
        await Create().PublishSitemap();

        // Assert
        _puts.Select(p => p.Key).Should().Equal("sitemap/sitemap-hubs-1.xml", "sitemap/sitemap.xml");
        _puts.Should().OnlyContain(p => p.BucketName == "content" && p.ContentType.StartsWith("application/xml"));
    }

    [Fact(DisplayName = "A file whose content hash equals the ETag already in R2 is not rewritten; a changed file is.")]
    public async Task UnchangedFilesSkipped()
    {
        // Arrange
        var files = SitemapBuilder.Build(_podcastData, [], [], ContentOptions.DefaultSitemapSiteOrigin);
        _existing.Add(Obj("sitemap/sitemap-hubs-1.xml", files.Chunks[0].Xml));
        _existing.Add(Obj("sitemap/sitemap.xml", "an older index"));

        // Act
        await Create().PublishSitemap();

        // Assert
        _puts.Select(p => p.Key).Should().Equal("sitemap/sitemap.xml");
    }

    [Fact(DisplayName =
        "Stale chunk files are deleted only under the sitemap prefix and only when named like a chunk; everything else in the bucket is left alone.")]
    public async Task StaleDeletionScopedToPrefix()
    {
        // Arrange
        _existing.AddRange([
            Obj("sitemap/sitemap-hubs-1.xml"), Obj("sitemap/sitemap-hubs-2.xml"), Obj("sitemap/sitemap-hubs-17.xml"),
            Obj("sitemap/notes.txt"), Obj("sitemap/sub/sitemap-hubs-3.xml"),
            Obj("sitemap-hubs-9.xml"), Obj("homepage"), Obj("sitemapx/sitemap-hubs-4.xml")
        ]);

        // Act
        await Create().PublishSitemap();

        // Assert
        _deleted.Should().Equal("sitemap/sitemap-hubs-17.xml", "sitemap/sitemap-hubs-2.xml");
    }

    [Fact(DisplayName =
        "When a chunk put fails, the publish fails, the index is not written and no stale chunk is deleted, so the live index never lists a missing chunk.")]
    public async Task FailedChunkPutLeavesIndexAndStaleUntouched()
    {
        // Arrange
        _existing.Add(Obj("sitemap/sitemap-hubs-9.xml"));
        _s3.Setup(c => c.PutObjectAsync(
                It.Is<PutObjectRequest>(r => r.Key == "sitemap/sitemap-hubs-1.xml"), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new AmazonS3Exception("synthetic put failure"));

        // Act
        var act = () => Create().PublishSitemap();

        // Assert
        await act.Should().ThrowAsync<AmazonS3Exception>();
        _puts.Should().BeEmpty();
        _deleted.Should().BeEmpty();
    }

    [Fact(DisplayName = "With no hubs nothing is written or deleted and the publish fails, so a failed read cannot wipe the live sitemap.")]
    public async Task NoHubsRefused()
    {
        // Arrange
        _podcastData = [];
        _existing.Add(Obj("sitemap/sitemap-hubs-1.xml"));

        // Act
        var act = () => Create().PublishSitemap();

        // Assert
        await act.Should().ThrowAsync<InvalidOperationException>();
        _puts.Should().BeEmpty();
        _deleted.Should().BeEmpty();
    }

    [Theory(DisplayName = "A blank sitemap key prefix is refused, so stale deletion can never be scoped to the whole bucket.")]
    [InlineData("")]
    [InlineData("  ")]
    [InlineData("/")]
    public async Task BlankPrefixRefused(string prefix)
    {
        // Arrange
        _prefix = prefix;

        // Act
        var act = () => Create().PublishSitemap();

        // Assert
        await act.Should().ThrowAsync<InvalidOperationException>();
        _puts.Should().BeEmpty();
        _deleted.Should().BeEmpty();
    }

    [Fact(DisplayName = "ContentOptions has a default sitemap prefix and site origin, so a host without the settings still starts.")]
    public void OptionsHaveDefaults()
    {
        // Arrange
        var options = new ContentOptions
        {
            BucketName = "b", HomepageKey = "h", PreProcessedHomepageKey = "p", SubjectsKey = "s", PeopleKey = "pe",
            FlairsKey = "f", LanguagesKey = "l", DiscoveryInfoKey = "d", SearchSuggestionsKey = "ss"
        };

        // Act

        // Assert
        options.SitemapKeyPrefix.Should().Be("sitemap");
        options.SitemapSiteOrigin.Should().Be("https://cultpodcasts.com");
    }
}
