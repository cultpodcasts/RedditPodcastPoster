using Api.Services.Discovery;
using FluentAssertions;
using Moq;
using Moq.AutoMock;
using RedditPodcastPoster.Discovery.Services;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.Models.Discovery;
using RedditPodcastPoster.Models.Episodes;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using Xunit;

namespace FunctionHost.Tests.Api.Services.Discovery;

/// <summary>
/// Policy (Jon, 18 Dec 2026, #1892; YouTube-only 19 Dec 2026, #1910): a YouTube-sourced discovery result (it has a YouTube
/// url) whose title carries the 📱 mobile-version indicator is hidden from the curator's discovery list, whether or not
/// hidden results are requested. A result with no YouTube url (Spotify / Apple) is listed as normal. Nothing is written.
/// </summary>
public class DiscoveryMobileVersionTitleRules
{
    private const string Phone = "\U0001F4F1";
    private readonly DomainTestFixture _fixture = new();
    private readonly AutoMocker _mocker = new();

    private DiscoveryResult Result(string title, bool youTube, bool spotify = false, bool apple = false) =>
        new()
        {
            Id = _fixture.CreateGuid(),
            EpisodeName = title,
            Urls = new DiscoveryResultUrls
            {
                YouTube = youTube ? new Uri($"https://www.youtube.com/watch?v={_fixture.CreateYouTubeId()}") : null,
                Spotify = spotify ? new Uri($"https://open.spotify.com/episode/{_fixture.CreateSpotifyId()}") : null,
                Apple = apple ? new Uri($"https://podcasts.apple.com/podcast/id1?i={_fixture.CreateAppleId()}") : null
            }
        };

    private Task<IReadOnlyList<string?>> ListedTitles(bool includeHidden, params string[] titles) =>
        ListedResults(includeHidden, titles.Select(t => Result(t, youTube: true)).ToArray());

    private async Task<IReadOnlyList<string?>> ListedResults(bool includeHidden, params DiscoveryResult[] results)
    {
        var document = new DiscoveryResultsDocument(DateTime.UtcNow, results) { SearchSince = "1.00:00:00" };
        _mocker.GetMock<IDiscoveryResultsRepository>().Setup(r => r.GetAllUnprocessed())
            .Returns(Items([document]));
        _mocker.GetMock<IDiscoveryResultsRepository>().Setup(r => r.GetAllPendingSupervisor())
            .Returns(Items(Array.Empty<DiscoveryResultsDocument>()));
        _mocker.GetMock<IDiscoveryResultDeduplicator>()
            .Setup(d => d.Deduplicate(It.IsAny<IEnumerable<DiscoveryResult>>()))
            // Order-sensitive stand-in for the real deduplicator: of results that are the same release (same title once
            // the 📱 is ignored) the first one seen wins. Moving the 📱 filter after it would drop the plain twin.
            .Returns((IEnumerable<DiscoveryResult> r) => r
                .GroupBy(x => MobileVersionTitle.PlainTitle(x.EpisodeName), StringComparer.OrdinalIgnoreCase)
                .Select(g => g.First())
                .ToList());
        var sut = _mocker.CreateInstance<DiscoveryResultsService>();

        var data = await sut.Get(includeHidden, CancellationToken.None);

        _mocker.GetMock<IDiscoveryResultsRepository>().Verify(r => r.Save(It.IsAny<DiscoveryResultsDocument>()), Times.Never);
        return data.Results.Select(x => x.EpisodeName).ToList();
    }

    [Theory(DisplayName =
        "The curator discovery list hides a result whose title carries the 📱 indicator (trailing, leading or mid-title), with or without hidden results requested, and keeps a 📱-free title.")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task mobile_titled_results_are_hidden_from_the_list(bool includeHidden)
    {
        // Arrange

        // Act
        var listed = await ListedTitles(includeHidden,
            $"Trailing {Phone}", $"{Phone} Leading", $"Mid {Phone} title", "A plain title");

        // Assert
        listed.Should().Equal("A plain title");
    }

    [Fact(DisplayName =
        "The plain-titled twin of a 📱 discovery result stays in the curator list.")]
    public async Task plain_twin_stays_listed()
    {
        // Arrange

        // Act
        var listed = await ListedTitles(false, $"The Right Wing War on Christmas {Phone}", "The Right Wing War on Christmas");

        // Assert
        listed.Should().Equal("The Right Wing War on Christmas");
    }

    [Fact(DisplayName =
        "A 📱-titled discovery result with only a Spotify or Apple url (no YouTube url) stays in the curator list; a 📱 result with a YouTube url is hidden even when it also has a Spotify url.")]
    public async Task mobile_titled_non_youtube_results_are_listed()
    {
        // Arrange

        // Act
        var listed = await ListedResults(false,
            Result($"Spotify only {Phone}", youTube: false, spotify: true),
            Result($"Apple only {Phone}", youTube: false, apple: true),
            Result($"YouTube and Spotify {Phone}", youTube: true, spotify: true),
            Result("YouTube plain", youTube: true));

        // Assert
        listed.Should().Equal($"Spotify only {Phone}", $"Apple only {Phone}", "YouTube plain");
    }

    private static async IAsyncEnumerable<T> Items<T>(IEnumerable<T> items)
    {
        foreach (var item in items)
        {
            yield return item;
            await Task.Yield();
        }
    }
}
