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
        "When the only RSS item has the episode title in different letter case and the same release, Index enrich " +
        "attaches the Sounds play URL, because title matching ignores case (#1657 / #1663).")]
    public async Task case_differing_rss_title_still_attaches_sounds_url()
    {
        // Arrange
        var (podcast, episode, release, title) = CreateSoundsPodcastAndEpisode();
        var rssTitle = title.ToUpperInvariant();
        rssTitle.Should().NotBe(title, "the RSS title must differ from the episode title only by letter case");
        var programmePid = CreateBbcProgrammePid();
        var playUrl = BBCUrlMatcher.TryExpandSoundsPayload(programmePid)!;
        _rssItems = [new BbcSoundsRssItem(rssTitle, release, programmePid, playUrl)];
        var sut = _mocker.CreateInstance<BbcSoundsEpisodeEnricher>();
        var context = new EnrichmentContext();

        // Act
        await sut.Enrich(new EnrichmentRequest(podcast, [episode], episode), new IndexingContext(), context);

        // Assert
        context.BbcSoundsUrlUpdated.Should().BeTrue();
        EpisodeServicePresence.TryGetUrl(episode, StreamingService.BbcSounds).Should().Be(playUrl);
    }

    [Fact(DisplayName =
        "When the only RSS item title contains the episode title in different letter case and has the same release, " +
        "Index enrich attaches the Sounds play URL, because equals-or-contains title matching ignores case.")]
    public async Task case_differing_rss_title_containing_episode_title_still_attaches_sounds_url()
    {
        // Arrange
        var (podcast, episode, release, title) = CreateSoundsPodcastAndEpisode();
        var rssTitle = $"{title.ToUpperInvariant()} Extended Cut";
        var programmePid = CreateBbcProgrammePid();
        var playUrl = BBCUrlMatcher.TryExpandSoundsPayload(programmePid)!;
        _rssItems = [new BbcSoundsRssItem(rssTitle, release, programmePid, playUrl)];
        var sut = _mocker.CreateInstance<BbcSoundsEpisodeEnricher>();
        var context = new EnrichmentContext();

        // Act
        await sut.Enrich(new EnrichmentRequest(podcast, [episode], episode), new IndexingContext(), context);

        // Assert
        context.BbcSoundsUrlUpdated.Should().BeTrue();
        EpisodeServicePresence.TryGetUrl(episode, StreamingService.BbcSounds).Should().Be(playUrl);
    }

    [Fact(DisplayName =
        "When one RSS item has the exact episode title and a second has the same title in different letter case, both " +
        "with the episode's release, Index enrich does not attach a Sounds URL, because the case-only extra " +
        "candidate makes the match ambiguous and ambiguity must fail safe.")]
    public async Task case_only_extra_candidate_with_same_release_keeps_match_ambiguous()
    {
        // Arrange
        var (podcast, episode, release, title) = CreateSoundsPodcastAndEpisode();
        var expected = EpisodeExpectation.From(episode);
        var exactPid = CreateBbcProgrammePid();
        var caseOnlyPid = CreateBbcProgrammePid();
        _rssItems =
        [
            new BbcSoundsRssItem(title, release, exactPid, BBCUrlMatcher.TryExpandSoundsPayload(exactPid)!),
            new BbcSoundsRssItem(
                title.ToUpperInvariant(), release, caseOnlyPid, BBCUrlMatcher.TryExpandSoundsPayload(caseOnlyPid)!)
        ];
        var sut = _mocker.CreateInstance<BbcSoundsEpisodeEnricher>();
        var context = new EnrichmentContext();

        // Act
        await sut.Enrich(new EnrichmentRequest(podcast, [episode], episode), new IndexingContext(), context);

        // Assert
        context.Updated.Should().BeFalse();
        EpisodeServicePresence.HasUrl(episode, StreamingService.BbcSounds).Should().BeFalse();
        episode.ShouldMatchExpectation(expected);
    }

    [Fact(DisplayName =
        "When two RSS items match the episode release and differ from the episode title and from each other only by " +
        "letter case, Index enrich does not attach a Sounds URL, because both are title matches and the match is " +
        "ambiguous.")]
    public async Task two_case_only_variants_with_same_release_are_ambiguous()
    {
        // Arrange
        var (podcast, episode, release, title) = CreateSoundsPodcastAndEpisode();
        var expected = EpisodeExpectation.From(episode);
        var upperPid = CreateBbcProgrammePid();
        var lowerPid = CreateBbcProgrammePid();
        _rssItems =
        [
            new BbcSoundsRssItem(
                title.ToUpperInvariant(), release, upperPid, BBCUrlMatcher.TryExpandSoundsPayload(upperPid)!),
            new BbcSoundsRssItem(
                title.ToLowerInvariant(), release, lowerPid, BBCUrlMatcher.TryExpandSoundsPayload(lowerPid)!)
        ];
        var sut = _mocker.CreateInstance<BbcSoundsEpisodeEnricher>();
        var context = new EnrichmentContext();

        // Act
        await sut.Enrich(new EnrichmentRequest(podcast, [episode], episode), new IndexingContext(), context);

        // Assert
        context.Updated.Should().BeFalse();
        EpisodeServicePresence.HasUrl(episode, StreamingService.BbcSounds).Should().BeFalse();
        episode.ShouldMatchExpectation(expected);
    }

    [Fact(DisplayName =
        "When a case-only title variant has a release far from the episode's, Index enrich still attaches the single " +
        "RSS item that matches title and release, because the release gate keeps the case-only extra from making " +
        "the match ambiguous.")]
    public async Task case_only_extra_candidate_with_different_release_does_not_block_the_match()
    {
        // Arrange
        var (podcast, episode, release, title) = CreateSoundsPodcastAndEpisode();
        var matchingPid = CreateBbcProgrammePid();
        var otherReleasePid = CreateBbcProgrammePid();
        var playUrl = BBCUrlMatcher.TryExpandSoundsPayload(matchingPid)!;
        _rssItems =
        [
            new BbcSoundsRssItem(title, release, matchingPid, playUrl),
            new BbcSoundsRssItem(
                title.ToUpperInvariant(),
                DomainTestFixture.UtcDateDaysAgo(60),
                otherReleasePid,
                BBCUrlMatcher.TryExpandSoundsPayload(otherReleasePid)!)
        ];
        var sut = _mocker.CreateInstance<BbcSoundsEpisodeEnricher>();
        var context = new EnrichmentContext();

        // Act
        await sut.Enrich(new EnrichmentRequest(podcast, [episode], episode), new IndexingContext(), context);

        // Assert
        context.BbcSoundsUrlUpdated.Should().BeTrue();
        EpisodeServicePresence.TryGetUrl(episode, StreamingService.BbcSounds).Should().Be(playUrl);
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

    private (Podcast Podcast, Episode Episode, DateTime Release, string Title) CreateSoundsPodcastAndEpisode()
    {
        var title = _fixture.CreateTitle();
        var release = DomainTestFixture.UtcDateDaysAgo(4);
        var podcast = _fixture.CreateSpotifyPrimaryPodcast(_fixture.CreateSpotifyId());
        podcast.BbcSoundsBrandPid = CreateBbcProgrammePid();
        var episode = _fixture.CreateSpotifyCatalogueEpisode(b => b
            .WithTitle(title)
            .WithRelease(release)
            .WithDuration(_fixture.CreateDuration()));
        episode.PodcastId = podcast.Id;
        return (podcast, episode, release, title);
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
