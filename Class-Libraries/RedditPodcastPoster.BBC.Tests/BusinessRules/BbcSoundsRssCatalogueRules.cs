using System.Net;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Moq;
using Moq.AutoMock;
using RedditPodcastPoster.BBC.Catalogue;
using RedditPodcastPoster.BBC.Clients;
using RedditPodcastPoster.BBC.Matching;
using RedditPodcastPoster.Episodes.TestSupport;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;

namespace RedditPodcastPoster.BBC.Tests.BusinessRules;

public class BbcSoundsRssCatalogueRules
{
    private readonly DomainTestFixture _fixture = new();
    private readonly AutoMocker _mocker = new();
    private readonly RecordingLogger<BbcSoundsRssCatalogue> _catalogueLogger = new();
    private HttpResponseMessage _httpResponse = new(HttpStatusCode.OK);

    public BbcSoundsRssCatalogueRules()
    {
        _mocker.Use<ILogger<BbcSoundsRssCatalogue>>(_catalogueLogger);
        _mocker.GetMock<IBBCHttpClient>()
            .Setup(x => x.GetAllowingNotFoundAsync(It.IsAny<Uri>()))
            .ReturnsAsync(() => _httpResponse);
    }

    [Fact(DisplayName =
        "RSS items expose title, release, programme PID from urn:bbc:podcast guid, and a Sounds play URL.")]
    public void parses_guid_programme_pid_into_sounds_play_url()
    {
        // Arrange
        var title = _fixture.CreateTitle();
        var programmePid = CreateBbcProgrammePid();
        var release = DomainTestFixture.UtcDateDaysAgo(5);
        var xml = $"""
            <?xml version="1.0" encoding="UTF-8"?>
            <rss version="2.0">
              <channel>
                <item>
                  <title>{System.Security.SecurityElement.Escape(title)}</title>
                  <guid isPermaLink="false">urn:bbc:podcast:{programmePid}</guid>
                  <link>http://www.bbc.co.uk/programmes/{programmePid}</link>
                  <pubDate>{release:R}</pubDate>
                </item>
              </channel>
            </rss>
            """;

        // Act
        var items = BbcSoundsRssCatalogue.ParseItems(xml);

        // Assert
        items.Should().ContainSingle();
        var item = items.Single();
        item.Title.Should().Be(title);
        item.ProgrammePid.Should().Be(programmePid);
        item.ReleaseUtc.Should().Be(release);
        item.PlayUrl.Should().Be(BBCUrlMatcher.TryExpandSoundsPayload(programmePid));
    }

    [Fact(DisplayName =
        "When the guid lacks a programme PID, the programmes link path still supplies the PID for the Sounds play URL.")]
    public void falls_back_to_programmes_link_for_programme_pid()
    {
        // Arrange
        var title = _fixture.CreateTitle();
        var programmePid = CreateBbcProgrammePid();
        var release = DomainTestFixture.UtcDateDaysAgo(2);
        var xml = $"""
            <?xml version="1.0" encoding="UTF-8"?>
            <rss version="2.0">
              <channel>
                <item>
                  <title>{System.Security.SecurityElement.Escape(title)}</title>
                  <guid isPermaLink="true">http://www.bbc.co.uk/programmes/{programmePid}</guid>
                  <link>http://www.bbc.co.uk/programmes/{programmePid}</link>
                  <pubDate>{release:R}</pubDate>
                </item>
              </channel>
            </rss>
            """;

        // Act
        var items = BbcSoundsRssCatalogue.ParseItems(xml);

        // Assert
        items.Should().ContainSingle();
        items.Single().ProgrammePid.Should().Be(programmePid);
        items.Single().PlayUrl.Should().Be(BBCUrlMatcher.TryExpandSoundsPayload(programmePid));
    }

    [Fact(DisplayName =
        "When the Sounds brand RSS returns 404, the catalogue skips with a Warning via GetAllowingNotFoundAsync " +
        "and does not call GetAsync, so the BBC client Error path is not used for an accepted miss.")]
    public async Task missing_rss_404_skips_via_allowing_not_found_get()
    {
        // Arrange
        var brandPid = CreateBbcProgrammePid();
        _httpResponse = new HttpResponseMessage(HttpStatusCode.NotFound);
        var sut = _mocker.CreateInstance<BbcSoundsRssCatalogue>();

        // Act
        var items = await sut.GetItemsAsync(brandPid);

        // Assert
        items.Should().BeNull();
        _mocker.GetMock<IBBCHttpClient>().Verify(
            x => x.GetAllowingNotFoundAsync(It.IsAny<Uri>()),
            Times.Once);
        _mocker.GetMock<IBBCHttpClient>().Verify(
            x => x.GetAsync(It.IsAny<Uri>()),
            Times.Never);
        _catalogueLogger.Entries.Should().Contain(entry =>
            entry.Level == LogLevel.Warning &&
            entry.Message.Contains("BBC Sounds RSS missing (404)", StringComparison.Ordinal));
    }

    private string CreateBbcProgrammePid()
    {
        const string alphabet = "abcdefghijklmnopqrstuvwxyz0123456789";
        var chars = new char[7];
        for (var i = 0; i < chars.Length; i++)
        {
            chars[i] = alphabet[Math.Abs(_fixture.Create<int>()) % alphabet.Length];
        }

        return "m" + new string(chars);
    }
}