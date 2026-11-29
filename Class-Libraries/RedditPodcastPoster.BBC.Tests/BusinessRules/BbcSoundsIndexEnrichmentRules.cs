using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Moq.AutoMock;
using RedditPodcastPoster.BBC.Catalogue;
using RedditPodcastPoster.BBC.Enrichers;
using RedditPodcastPoster.BBC.Matching;
using RedditPodcastPoster.Episodes.TestSupport;
using RedditPodcastPoster.Episodes.TestSupport.Assertions;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.Models.Episodes;
using RedditPodcastPoster.Models.Podcasts;
using RedditPodcastPoster.PodcastServices.Abstractions.Models;

namespace RedditPodcastPoster.BBC.Tests.BusinessRules;

public class BbcSoundsIndexEnrichmentRules
{
    private readonly AutoMocker _mocker = new();
    private readonly DomainTestFixture _fixture = new();
    private IReadOnlyList<BbcSoundsRssItem>? _rssItems = [];

    public BbcSoundsIndexEnrichmentRules()
    {
        _mocker.Use(EpisodeDomainTestServices.CreatePlatformMatcher());
        _mocker.Use(NullLogger<BbcSoundsEpisodeEnricher>.Instance);
        _mocker.GetMock<IBbcSoundsRssCatalogue>()
            .Setup(x => x.GetItemsAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => _rssItems);
    }

    [Fact(DisplayName =
        "When the podcast has a BBC Sounds brand PID and an RSS item matches an episode by title and release, " +
        "Index enrich attaches the Sounds play URL and leaves Spotify identity unchanged.")]
    public async Task attaches_sounds_play_url_on_title_and_release_match_preserving_spotify()
    {
        // Arrange
        var brandPid = CreateBbcProgrammePid();
        var programmePid = CreateBbcProgrammePid();
        var title = _fixture.CreateTitle();
        var release = DomainTestFixture.UtcDateDaysAgo(3);
        var podcast = _fixture.CreateSpotifyPrimaryPodcast(_fixture.CreateSpotifyId());
        podcast.BbcSoundsBrandPid = brandPid;
        var episode = _fixture.CreateSpotifyCatalogueEpisode(b => b
            .WithTitle(title)
            .WithRelease(release)
            .WithDuration(_fixture.CreateDuration()));
        episode.PodcastId = podcast.Id;
        var spotifyExpected = EpisodeExpectation.From(episode);
        var playUrl = BBCUrlMatcher.TryExpandSoundsPayload(programmePid)!;
        _rssItems =
        [
            new BbcSoundsRssItem(title, release, programmePid, playUrl)
        ];
        var sut = _mocker.CreateInstance<BbcSoundsEpisodeEnricher>();
        var context = new EnrichmentContext();

        // Act
        await sut.Enrich(
            new EnrichmentRequest(podcast, [episode], episode),
            new IndexingContext(),
            context);

        // Assert
        context.BbcSoundsUrlUpdated.Should().BeTrue();
        context.Updated.Should().BeTrue();
        EpisodeServicePresence.TryGetUrl(episode, StreamingService.BbcSounds).Should().Be(playUrl);
        episode.ShouldMatchExpectation(spotifyExpected);
    }

    [Fact(DisplayName =
        "When no RSS item matches the episode title and release, Index enrich does not write a BBC Sounds URL.")]
    public async Task no_match_does_not_write_sounds_url()
    {
        // Arrange
        var brandPid = CreateBbcProgrammePid();
        var programmePid = CreateBbcProgrammePid();
        var podcast = _fixture.CreateSpotifyPrimaryPodcast(_fixture.CreateSpotifyId());
        podcast.BbcSoundsBrandPid = brandPid;
        var episode = _fixture.CreateSpotifyCatalogueEpisode(b => b
            .WithTitle(_fixture.CreateTitle())
            .WithRelease(DomainTestFixture.UtcDateDaysAgo(2))
            .WithDuration(_fixture.CreateDuration()));
        episode.PodcastId = podcast.Id;
        var expected = EpisodeExpectation.From(episode);
        _rssItems =
        [
            new BbcSoundsRssItem(
                _fixture.CreateTitleNotContainedIn(episode.Title),
                DomainTestFixture.UtcDateDaysAgo(40),
                programmePid,
                BBCUrlMatcher.TryExpandSoundsPayload(programmePid)!)
        ];
        var sut = _mocker.CreateInstance<BbcSoundsEpisodeEnricher>();
        var context = new EnrichmentContext();

        // Act
        await sut.Enrich(
            new EnrichmentRequest(podcast, [episode], episode),
            new IndexingContext(),
            context);

        // Assert
        context.Updated.Should().BeFalse();
        EpisodeServicePresence.HasUrl(episode, StreamingService.BbcSounds).Should().BeFalse();
        episode.ShouldMatchExpectation(expected);
    }

    [Fact(DisplayName =
        "When more than one RSS item matches the episode title and release, Index enrich does not attach a Sounds URL " +
        "because the match is ambiguous.")]
    public async Task ambiguous_match_does_not_write_sounds_url()
    {
        // Arrange
        var brandPid = CreateBbcProgrammePid();
        var title = _fixture.CreateTitle();
        var release = DomainTestFixture.UtcDateDaysAgo(4);
        var podcast = _fixture.CreateSpotifyPrimaryPodcast(_fixture.CreateSpotifyId());
        podcast.BbcSoundsBrandPid = brandPid;
        var episode = _fixture.CreateSpotifyCatalogueEpisode(b => b
            .WithTitle(title)
            .WithRelease(release)
            .WithDuration(_fixture.CreateDuration()));
        episode.PodcastId = podcast.Id;
        var expected = EpisodeExpectation.From(episode);
        var firstPid = CreateBbcProgrammePid();
        var secondPid = CreateBbcProgrammePid();
        _rssItems =
        [
            new BbcSoundsRssItem(title, release, firstPid, BBCUrlMatcher.TryExpandSoundsPayload(firstPid)!),
            new BbcSoundsRssItem(title, release, secondPid, BBCUrlMatcher.TryExpandSoundsPayload(secondPid)!)
        ];
        var sut = _mocker.CreateInstance<BbcSoundsEpisodeEnricher>();
        var context = new EnrichmentContext();

        // Act
        await sut.Enrich(
            new EnrichmentRequest(podcast, [episode], episode),
            new IndexingContext(),
            context);

        // Assert
        context.Updated.Should().BeFalse();
        EpisodeServicePresence.HasUrl(episode, StreamingService.BbcSounds).Should().BeFalse();
        episode.ShouldMatchExpectation(expected);
    }

    [Fact(DisplayName =
        "When the BBC Sounds RSS feed is missing, Index enrich logs the skip path and does not write a Sounds URL.")]
    public async Task missing_rss_does_not_write_sounds_url()
    {
        // Arrange
        var brandPid = CreateBbcProgrammePid();
        var podcast = _fixture.CreateSpotifyPrimaryPodcast(_fixture.CreateSpotifyId());
        podcast.BbcSoundsBrandPid = brandPid;
        var episode = _fixture.CreateSpotifyCatalogueEpisode(b => b
            .WithDuration(_fixture.CreateDuration()));
        episode.PodcastId = podcast.Id;
        var expected = EpisodeExpectation.From(episode);
        _rssItems = null;
        var sut = _mocker.CreateInstance<BbcSoundsEpisodeEnricher>();
        var context = new EnrichmentContext();

        // Act
        await sut.Enrich(
            new EnrichmentRequest(podcast, [episode], episode),
            new IndexingContext(),
            context);

        // Assert
        context.Updated.Should().BeFalse();
        EpisodeServicePresence.HasUrl(episode, StreamingService.BbcSounds).Should().BeFalse();
        episode.ShouldMatchExpectation(expected);
    }

    [Fact(DisplayName =
        "When a matching Sounds play URL is already on another episode of the podcast, Index enrich does not " +
        "attach that URL a second time.")]
    public async Task url_already_on_another_episode_is_not_reattached()
    {
        // Arrange
        var brandPid = CreateBbcProgrammePid();
        var programmePid = CreateBbcProgrammePid();
        var title = _fixture.CreateTitle();
        var release = DomainTestFixture.UtcDateDaysAgo(1);
        var playUrl = BBCUrlMatcher.TryExpandSoundsPayload(programmePid)!;
        var podcast = _fixture.CreateSpotifyPrimaryPodcast(_fixture.CreateSpotifyId());
        podcast.BbcSoundsBrandPid = brandPid;
        var owner = _fixture.CreateSpotifyCatalogueEpisode(b => b
            .WithTitle(_fixture.CreateTitleNotContainedIn(title))
            .WithRelease(DomainTestFixture.UtcDateDaysAgo(10))
            .WithDuration(_fixture.CreateDuration()));
        owner.PodcastId = podcast.Id;
        EpisodeServicePresence.Upsert(owner, StreamingService.BbcSounds, playUrl, null);
        var episode = _fixture.CreateSpotifyCatalogueEpisode(b => b
            .WithTitle(title)
            .WithRelease(release)
            .WithDuration(_fixture.CreateDuration()));
        episode.PodcastId = podcast.Id;
        var expected = EpisodeExpectation.From(episode);
        _rssItems =
        [
            new BbcSoundsRssItem(title, release, programmePid, playUrl)
        ];
        var sut = _mocker.CreateInstance<BbcSoundsEpisodeEnricher>();
        var context = new EnrichmentContext();

        // Act
        await sut.Enrich(
            new EnrichmentRequest(podcast, [owner, episode], episode),
            new IndexingContext(),
            context);

        // Assert
        context.Updated.Should().BeFalse();
        EpisodeServicePresence.HasUrl(episode, StreamingService.BbcSounds).Should().BeFalse();
        episode.ShouldMatchExpectation(expected);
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
