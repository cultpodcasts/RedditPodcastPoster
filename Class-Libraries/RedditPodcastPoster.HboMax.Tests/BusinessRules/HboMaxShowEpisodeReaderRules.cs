using FluentAssertions;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.HboMax.Episodes;
using static RedditPodcastPoster.HboMax.Tests.BusinessRules.HboMaxShowPageFixtures;

namespace RedditPodcastPoster.HboMax.Tests.BusinessRules;

/// <summary>#1811: the episodes of a show are read from its public HBO Max pages.</summary>
public class HboMaxShowEpisodeReaderRules
{
    private readonly DomainTestFixture _fixture = new();
    private readonly List<string> _requested = [];
    private readonly string _showPath;
    private readonly string _showUrl;

    public HboMaxShowEpisodeReaderRules()
    {
        _showPath = $"/gb/en/show/{_fixture.CreateGuid()}";
        _showUrl = $"https://www.hbomax.com{_showPath}";
    }

    private HboMaxShowEpisodeReader Sut(Dictionary<string, string> pages) => new(Factory(pages, _requested));

    [Fact(DisplayName =
        "A show page lists one season's episodes, so each other season is read from its own season page.")]
    public async Task every_season_is_read()
    {
        // Arrange
        var first = _fixture.CreateTitle();
        var second = _fixture.CreateTitle();
        var sut = Sut(new Dictionary<string, string>
        {
            [_showUrl] = Page((1, 1, [Episode(_showPath, 1, 1, first)]), (2, 1, [])),
            [$"{_showUrl}/s2"] = Page((1, 1, []), (2, 1, [Episode(_showPath, 2, 1, second)]))
        });

        // Act
        var result = await sut.Read(new Uri(_showUrl), CancellationToken.None);

        // Assert
        result.Error.Should().BeNull();
        result.IncompleteSeasons.Should().BeEmpty();
        result.Episodes.Select(x => (x.SeasonNumber, x.EpisodeNumber, x.Title))
            .Should().Equal((1, 1, first), (2, 1, second));
        result.Episodes[0].Url.ToString().Should().Be($"{_showUrl}/s1/e1-slug/id1");
    }

    [Fact(DisplayName = "A stored season-page link reads the whole show.")]
    public async Task season_link_reads_the_show()
    {
        // Arrange
        var sut = Sut(new Dictionary<string, string>
        {
            [_showUrl] = Page((1, 1, [Episode(_showPath, 1, 1, _fixture.CreateTitle())]))
        });

        // Act
        await sut.Read(new Uri($"{_showUrl}/s2"), CancellationToken.None);

        // Assert
        _requested.Should().Equal(_showUrl);
    }

    [Fact(DisplayName = "A season with fewer episodes than it declares is reported as incomplete.")]
    public async Task short_season_is_reported()
    {
        // Arrange
        var sut = Sut(new Dictionary<string, string>
        {
            [_showUrl] = Page((1, 9, [Episode(_showPath, 1, 1, _fixture.CreateTitle())]), (2, 6, []))
        });

        // Act
        var result = await sut.Read(new Uri(_showUrl), CancellationToken.None);

        // Assert
        result.IncompleteSeasons.Should().Equal(1, 2);
    }

    [Theory(DisplayName = "Only an https HBO Max show page is fetched.")]
    [InlineData("https://example.com/show/abc")]
    [InlineData("http://www.hbomax.com/gb/en/show/abc")]
    [InlineData("https://www.hbomax.com/gb/en/movie/abc")]
    public async Task other_links_are_not_fetched(string url)
    {
        // Arrange
        var sut = Sut([]);

        // Act
        var result = await sut.Read(new Uri(url), CancellationToken.None);

        // Assert
        result.Error.Should().NotBeNull();
        _requested.Should().BeEmpty();
    }

    [Fact(DisplayName = "A page with no readable seasons is an error, not an empty show.")]
    public async Task unreadable_page_is_an_error()
    {
        // Arrange
        var sut = Sut(new Dictionary<string, string> { [_showUrl] = "<html></html>" });

        // Act
        var result = await sut.Read(new Uri(_showUrl), CancellationToken.None);

        // Assert
        result.Error.Should().NotBeNull();
    }

    [Fact(DisplayName = "An episode link that leaves the show page's site is not used.")]
    public async Task off_site_link_is_dropped()
    {
        // Arrange
        var elsewhere = new { episodeNumber = 1, title = new { full = _fixture.CreateTitle() }, episodeUrl = "https://example.com/e1" };
        var sut = Sut(new Dictionary<string, string> { [_showUrl] = Page((1, 1, [elsewhere])) });

        // Act
        var result = await sut.Read(new Uri(_showUrl), CancellationToken.None);

        // Assert
        result.Episodes.Should().BeEmpty();
        result.IncompleteSeasons.Should().Equal(1);
    }

    [Fact(DisplayName = "An entry that cannot be read leaves its season incomplete even with no declared count.")]
    public async Task unreadable_entry_is_reported()
    {
        // Arrange
        var sut = Sut(new Dictionary<string, string>
        {
            [_showUrl] = Page((1, 0, [Episode(_showPath, 1, 1, _fixture.CreateTitle()), new { episodeNumber = 2 }]))
        });

        // Act
        var result = await sut.Read(new Uri(_showUrl), CancellationToken.None);

        // Assert
        result.Episodes.Should().ContainSingle();
        result.IncompleteSeasons.Should().Equal(1);
    }

    [Fact(DisplayName = "A show page that redirects away from HBO Max is not read.")]
    public async Task redirect_away_is_unreadable()
    {
        // Arrange
        var sut = new HboMaxShowEpisodeReader(Factory(
            new Dictionary<string, string> { [_showUrl] = Page((1, 1, [Episode(_showPath, 1, 1, _fixture.CreateTitle())])) },
            _requested,
            answeredFrom: new Uri($"https://example.com{_showPath}")));

        // Act
        var result = await sut.Read(new Uri(_showUrl), CancellationToken.None);

        // Assert
        result.Error.Should().NotBeNull();
        result.Episodes.Should().BeEmpty();
    }
}
