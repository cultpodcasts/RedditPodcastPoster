using Amazon.S3;
using Amazon.S3.Model;
using FluentAssertions;
using Microsoft.Extensions.Options;
using Moq;
using Moq.AutoMock;
using RedditPodcastPoster.ContentPublisher.Configuration;
using RedditPodcastPoster.ContentPublisher.Publishers;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.Models.Services;
using RedditPodcastPoster.Models.TvShows;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using Xunit;

namespace RedditPodcastPoster.ContentPublisher.Tests.BusinessRules;

public class TvShowLinksPublisherRules
{
    private readonly DomainTestFixture _fixture = new();
    private readonly AutoMocker _mocker = new();
    private readonly List<TvShow> _shows = [];
    private PutObjectRequest? _put;

    public TvShowLinksPublisherRules()
    {
        _mocker.Use(Options.Create(new ContentOptions
        {
            BucketName = "content", HomepageKey = "h", PreProcessedHomepageKey = "p", SubjectsKey = "s",
            PeopleKey = "pe", FlairsKey = "f", LanguagesKey = "l", DiscoveryInfoKey = "d",
            SearchSuggestionsKey = "ss"
        }));
        _mocker.GetMock<ITvShowRepository>().Setup(r => r.GetAll()).Returns(() => _shows.ToAsyncEnumerable());
        _mocker.GetMock<IAmazonS3>()
            .Setup(c => c.PutObjectAsync(It.IsAny<PutObjectRequest>(), It.IsAny<CancellationToken>()))
            .Callback((PutObjectRequest r, CancellationToken _) => _put = r)
            .ReturnsAsync(new PutObjectResponse());
    }

    private TvShow AddShow(Action<TvShow>? customise = null)
    {
        var show = new TvShow(_fixture.CreateTitle())
        {
            Id = _fixture.CreateGuid(),
            Services = new Dictionary<string, ServiceLink>
            {
                ["netflix"] = new() { Url = new Uri("https://www.netflix.com/title/81000001") }
            }
        };
        customise?.Invoke(show);
        _shows.Add(show);
        return show;
    }

    private Task<bool> Publish() => _mocker.CreateInstance<TvShowLinksPublisher>().PublishTvShowLinks();

    [Fact(DisplayName =
        "The published TV show links list each live show that has a watch link by name, under R2 key 'tvshow-links', and leave out removed shows and shows with no link.")]
    public async Task publishes_only_live_shows_with_links()
    {
        // Arrange
        var linked = AddShow();
        var removed = AddShow(s => s.Removed = true);
        var bare = AddShow(s => s.Services = null);

        // Act
        var published = await Publish();

        // Assert
        published.Should().BeTrue();
        _put!.Key.Should().Be("tvshow-links");
        _put.ContentBody.Should().Contain($"\"name\":\"{linked.Name}\"")
            .And.Contain("\"urls\":{\"netflix\":\"https://www.netflix.com/title/81000001\"}");
        _put.ContentBody.Should().NotContain(removed.Name).And.NotContain(bare.Name);
    }

    [Fact(DisplayName =
        "A stored link that is not http(s) is not published, because the links are rendered on a public page.")]
    public async Task non_http_links_are_not_published()
    {
        // Arrange
        AddShow(s => s.Services = new Dictionary<string, ServiceLink>
        {
            ["netflix"] = new() { Url = new Uri("javascript:void(0)") }
        });

        // Act
        await Publish();

        // Assert
        _put!.ContentBody.Should().Be("{\"shows\":[]}");
    }

    [Fact(DisplayName =
        "When the upload fails, publishing returns false without throwing, so a saved curator edit is not reported as failed.")]
    public async Task upload_failure_does_not_throw()
    {
        // Arrange
        AddShow();
        _mocker.GetMock<IAmazonS3>()
            .Setup(c => c.PutObjectAsync(It.IsAny<PutObjectRequest>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new AmazonS3Exception("synthetic failure"));

        // Act
        var published = await Publish();

        // Assert
        published.Should().BeFalse();
    }
}
