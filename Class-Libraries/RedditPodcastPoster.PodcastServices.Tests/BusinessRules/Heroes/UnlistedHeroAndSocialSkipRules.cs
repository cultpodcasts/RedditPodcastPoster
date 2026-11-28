using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using RedditPodcastPoster.Configuration.Options;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.PodcastServices.Abstractions.Heroes;
using RedditPodcastPoster.SocialPosting.Episodes;
using Xunit;

namespace RedditPodcastPoster.PodcastServices.Tests.BusinessRules.Heroes;

/// <summary>#1606: unlisted series never enter hero auto-promote or social posting pipelines.</summary>
public class UnlistedHeroAndSocialSkipRules
{
    private readonly DomainTestFixture _fixture = new();

    private PodcastEpisodeFilter CreateFilter() =>
        new(
            Options.Create(new DelayedYouTubePublication { EvaluationThreshold = TimeSpan.FromDays(7) }),
            NullLogger<PodcastEpisodeFilter>.Instance);

    [Fact(DisplayName =
        "Plain English rule: when a podcast is unlisted even with AlwaysPromoteAsHero, then hero auto-promote skip reason is Unlisted, " +
        "because unlisted series must never enter homepage/hero promotion (#1606).")]
    public void hero_auto_promote_skips_unlisted_podcast()
    {
        // Arrange
        var podcast = _fixture.CreatePodcast(p =>
        {
            p.AlwaysPromoteAsHero = true;
            p.Unlisted = true;
        });
        var episode = _fixture.CreateEpisode(e =>
        {
            e.ReleaseUtc = DomainTestFixture.UtcDaysAgo(1);
            e.Ignored = false;
            e.Removed = false;
        });

        // Act
        var reason = HeroAutoPromoteSelector.GetSkipReason(podcast, episode, DomainTestFixture.UtcToday);
        var ids = HeroAutoPromoteSelector.SelectEpisodeIds(podcast, [episode], DomainTestFixture.UtcToday);

        // Assert
        reason.Should().Be(HeroAutoPromoteSkipReason.Unlisted);
        ids.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "Plain English rule: when a podcast is unlisted, then Bluesky-ready and tweet-ready selectors return no episodes, " +
        "because unlisted series must never enter social posting (#1606).")]
    public async Task social_selectors_skip_unlisted_podcast()
    {
        // Arrange
        var sut = CreateFilter();
        var podcast = _fixture.CreateSpotifyPrimaryPodcast(_fixture.CreateSpotifyId());
        podcast.Unlisted = true;
        var episode = _fixture.CreateStoredEpisodeWithSpotifyOnly(
            podcast,
            release: DomainTestFixture.UtcAtTime(-2, _fixture.CreateNonMidnightTimeOfDay()));

        // Act
        var bluesky = await sut.GetMostRecentBlueskyReadyEpisodes(podcast, [episode], numberOfDays: 7);
        var tweets = await sut.GetMostRecentUntweetedEpisodes(podcast, [episode], numberOfDays: 7);

        // Assert
        bluesky.Should().BeEmpty();
        tweets.Should().BeEmpty();
    }
}
