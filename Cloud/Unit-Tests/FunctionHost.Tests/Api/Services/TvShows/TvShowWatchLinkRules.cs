using System.Text.Json;
using Api.Dtos.Extensions;
using Api.Models;
using Api.Services.TvShows;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Moq.AutoMock;
using RedditPodcastPoster.Catalogue.Identity;
using RedditPodcastPoster.ContentPublisher.Publishers;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.Models.Services;
using RedditPodcastPoster.Models.TvShows;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using RedditPodcastPoster.Tmdb.Models;
using Xunit;

namespace FunctionHost.Tests.Api.Services.TvShows;

public class TvShowWatchLinkRules
{
    private readonly DomainTestFixture _fixture = new();
    private readonly AutoMocker _mocker = new();
    private readonly SearchCleanupMock _search = new();
    private TvShow? _saved;

    public TvShowWatchLinkRules()
    {
        _mocker.Use(NullLogger<TvShowService>.Instance);
        _mocker.Use(_search.Cleanup);
        _mocker.GetMock<ITvShowRepository>().SetupSaveViaReplace(show => _saved = show);
        _mocker.GetMock<ITvShowEpisodeRepository>()
            .Setup(r => r.GetByTvShowId(It.IsAny<Guid>()))
            .Returns(() => Array.Empty<TvShowEpisode>().ToAsyncEnumerable());
        _mocker.GetMock<IIdentityMetadataEnricher>()
            .Setup(e => e.FetchTvShowAsync(It.IsAny<int?>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((TmdbShowMetadata?)null);
    }

    private TvShow CreateShow(Action<TvShow>? customise = null)
    {
        var show = new TvShow(_fixture.CreateTitle()) { Id = _fixture.CreateGuid() };
        customise?.Invoke(show);
        _mocker.GetMock<ITvShowRepository>().Setup(r => r.GetTvShow(show.Id)).ReturnsAsync(show);
        return show;
    }

    private Task<TvShowUpdateResult> Update(TvShow show, TvShowChangeRequest change) =>
        _mocker.CreateInstance<TvShowService>()
            .UpdateAsync(new TvShowChangeRequestWrapper(show.Id, change), CancellationToken.None);

    private static ServiceLink Link(string url) => new() { Url = new Uri(url, UriKind.RelativeOrAbsolute) };

    [Fact(DisplayName =
        "PATCH TV show stores a Netflix link under 'netflix' and an HBO Max link under 'hboMax', resolved from the URL, and keeps the trailers and latestReleased.")]
    public async Task patch_stores_watch_links_and_keeps_trailers()
    {
        // Arrange
        var latest = DomainTestFixture.UtcDaysAgo(3);
        var trailer = new TvShowTrailer { Id = _fixture.CreateGuid(), Url = new Uri("https://example.test/trailer") };
        var show = CreateShow(s =>
        {
            s.Trailers = [trailer];
            s.LatestReleased = latest;
        });

        // Act
        var result = await Update(show, new TvShowChangeRequest
        {
            Services = new Dictionary<string, ServiceLink>
            {
                ["other"] = Link("https://www.netflix.com/title/81000001"),
                ["another"] = Link("https://play.hbomax.com/show/synthetic-id")
            }
        });

        // Assert
        result.Status.Should().Be(TvShowUpdateStatus.Accepted);
        _saved!.Services!.Keys.Should().BeEquivalentTo("netflix", "hboMax");
        _saved.Trailers.Should().ContainSingle().Which.Id.Should().Be(trailer.Id);
        _saved.LatestReleased.Should().Be(latest);
        _mocker.GetMock<ITvShowLinksPublisher>()
            .Verify(p => p.PublishTvShowLinks(It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact(DisplayName = "PATCH TV show with a blank url and image for a key removes that watch link only.")]
    public async Task patch_blank_url_removes_the_key()
    {
        // Arrange
        var show = CreateShow(s => s.Services = new Dictionary<string, ServiceLink>
        {
            ["netflix"] = Link("https://www.netflix.com/title/81000001"),
            ["hboMax"] = Link("https://play.hbomax.com/show/synthetic-id")
        });

        // Act
        var result = await Update(show, new TvShowChangeRequest
        {
            Services = new Dictionary<string, ServiceLink> { ["netflix"] = new() }
        });

        // Assert
        result.Status.Should().Be(TvShowUpdateStatus.Accepted);
        _saved!.Services!.Keys.Should().Equal("hboMax");
    }

    [Fact(DisplayName =
        "PATCH TV show with a watch link that is not an absolute http(s) URL is a 400 and saves nothing.")]
    public async Task patch_invalid_url_is_refused()
    {
        // Arrange
        var show = CreateShow();

        // Act
        var result = await Update(show, new TvShowChangeRequest
        {
            Services = new Dictionary<string, ServiceLink> { ["netflix"] = Link("not-a-url") }
        });

        // Assert
        result.Status.Should().Be(TvShowUpdateStatus.BadRequest);
        _saved.Should().BeNull();
    }

    [Fact(DisplayName =
        "PATCH TV show that does not touch watch links or removal keeps the links and publishes nothing.")]
    public async Task unrelated_patch_keeps_links_and_publishes_nothing()
    {
        // Arrange
        var show = CreateShow(s => s.Services = new Dictionary<string, ServiceLink>
        {
            ["netflix"] = Link("https://www.netflix.com/title/81000001")
        });

        // Act
        await Update(show, new TvShowChangeRequest { HashTag = "#Synthetic" });

        // Assert
        _saved!.Services!.Keys.Should().Equal("netflix");
        _mocker.GetMock<ITvShowLinksPublisher>()
            .Verify(p => p.PublishTvShowLinks(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Theory(DisplayName =
        "Removing or restoring a TV show that has watch links publishes them again, because a removed show's links leave the public page.")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task removed_change_republishes(bool removed)
    {
        // Arrange
        var show = CreateShow(s =>
        {
            s.Removed = !removed;
            s.Services = new Dictionary<string, ServiceLink> { ["netflix"] = Link("https://www.netflix.com/title/81000001") };
        });

        // Act
        await Update(show, new TvShowChangeRequest { Removed = removed });

        // Assert
        _mocker.GetMock<ITvShowLinksPublisher>()
            .Verify(p => p.PublishTvShowLinks(It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact(DisplayName =
        "A watch link on a host no streaming service recognises is stored under the key the client sent, as for a film.")]
    public async Task unrecognised_host_keeps_the_client_key()
    {
        // Arrange
        var show = CreateShow();

        // Act
        var result = await Update(show, new TvShowChangeRequest
        {
            Services = new Dictionary<string, ServiceLink> { ["netflix"] = Link("https://example.test/watch") }
        });

        // Assert
        result.Status.Should().Be(TvShowUpdateStatus.Accepted);
        _saved!.Services!["netflix"].Url.Should().Be(new Uri("https://example.test/watch"));
    }

    [Fact(DisplayName =
        "The PATCH body's services reach the model and the curator GET returns them under 'services', omitted when the show has none.")]
    public void dto_round_trip_carries_services()
    {
        // Arrange
        var dto = JsonSerializer.Deserialize<global::Api.Dtos.TvShowChangeRequest>(
            """{"services":{"netflix":{"url":"https://www.netflix.com/title/81000001"}}}""")!;
        var show = new TvShow(_fixture.CreateTitle()) { Id = _fixture.CreateGuid() };
        var bare = new TvShow(_fixture.CreateTitle()) { Id = _fixture.CreateGuid() };

        // Act
        var model = dto.ToModel();
        show.Services = model.Services;

        // Assert
        show.ToDto().Services!["netflix"].Url.Should().Be(new Uri("https://www.netflix.com/title/81000001"));
        JsonSerializer.Serialize(bare.ToDto()).Should().NotContain("\"services\"");
    }
}
