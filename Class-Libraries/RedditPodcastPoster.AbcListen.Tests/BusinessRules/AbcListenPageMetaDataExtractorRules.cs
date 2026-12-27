using System.Text.Json;
using FluentAssertions;
using Moq.AutoMock;
using RedditPodcastPoster.AbcListen.Extractors;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.OpenGraph.Extractors;

namespace RedditPodcastPoster.AbcListen.Tests.BusinessRules;

/// <summary>#2159: what is read from an ABC listen episode page.</summary>
public class AbcListenPageMetaDataExtractorRules
{
    private readonly DomainTestFixture _fixture = new();
    private readonly AutoMocker _mocker = new();

    [Fact(DisplayName =
        "Title (without the ABC listen suffix), duration, release date and series come from the episode page.")]
    public async Task episode_page_is_read()
    {
        // Arrange
        var title = _fixture.CreateTitle();
        var series = _fixture.CreateTitle();
        var published = DomainTestFixture.UtcDaysAgo(3);
        var data = JsonSerializer.Serialize(new Dictionary<string, object>
        {
            ["@type"] = "PodcastEpisode",
            ["name"] = title,
            ["datePublished"] = published.ToString("yyyy-MM-ddTHH:mm:ssZ"),
            ["duration"] = "PT35M8S",
            ["partOfSeries"] = new Dictionary<string, object> { ["@type"] = "PodcastSeries", ["name"] = series }
        });
        var html = $"<html><head><meta property=\"og:title\" content=\"{title} - ABC listen\"/>" +
                   $"<script type=\"application/ld+json\">{data}</script></head></html>";
        _mocker.Use(new OpenGraphPageMetaDataExtractor());
        var sut = _mocker.CreateInstance<AbcListenPageMetaDataExtractor>();

        // Act
        var result = await sut.ExtractFromHtml(_fixture.Create<Uri>(), html);

        // Assert
        result.Title.Should().Be(title);
        result.Duration.Should().Be(new TimeSpan(0, 35, 8));
        result.Release.Should().Be(published);
        result.ShowName.Should().Be(series);
        result.Publisher.Should().Be(AbcListenPageMetaDataExtractor.Publisher);
    }
}
