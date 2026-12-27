using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using RedditPodcastPoster.EpisodeLookup.Extensions;
using RedditPodcastPoster.Episodes.Extensions;
using RedditPodcastPoster.Episodes.Matching;
using RedditPodcastPoster.Episodes.Merging;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.Models.Episodes;
using RedditPodcastPoster.PodcastServices.Abstractions.Matching;
using RedditPodcastPoster.PodcastServices.Merging;

namespace RedditPodcastPoster.Episodes.Tests.BusinessRules.Merging;

/// <summary>The read-only match lookup behind the podcast merge preview (#2036).</summary>
public class FindMatchRules
{
    private readonly DomainTestFixture _fixture = new();

    private static EpisodeMerger Merger()
    {
        var services = new ServiceCollection();
        services.AddEpisodesDomain().AddEpisodeLookup();
        var provider = services.BuildServiceProvider();
        return new EpisodeMerger(
            provider.GetRequiredService<IEpisodePlatformMatcher>(),
            provider.GetRequiredService<IEpisodePlatformMerger>(),
            provider.GetRequiredService<IEpisodeMergeCandidateScorer>(),
            NullLogger<EpisodeMerger>.Instance);
    }

    [Fact(DisplayName =
        "The lookup names the stored episode with the same Spotify id and changes neither episode, because a preview must not merge.")]
    public void same_platform_id_is_found_without_merging()
    {
        // Arrange
        var podcast = _fixture.CreatePodcast();
        var spotifyId = _fixture.CreateSpotifyId();
        var stored = _fixture.CreateStoredEpisode(podcast,
            e => EpisodeServicePresence.SetSpotifyIdentity(e, spotifyId));
        var incoming = _fixture.CreateStoredEpisode(podcast,
            e => EpisodeServicePresence.SetSpotifyIdentity(e, spotifyId));
        var storedTitle = stored.Title;
        var incomingId = incoming.Id;

        // Act
        var lookup = Merger().FindMatch(podcast, incoming, [stored]);

        // Assert
        lookup.Match.Should().BeSameAs(stored);
        lookup.Ambiguous.Should().BeFalse();
        stored.Title.Should().Be(storedTitle);
        incoming.Id.Should().Be(incomingId);
    }

    [Fact(DisplayName =
        "Two stored episodes that match equally well are reported as ambiguous with no match, so a preview cannot " +
        "name the wrong one.")]
    public void equal_matches_are_ambiguous()
    {
        // Arrange
        var podcast = _fixture.CreatePodcast();
        var spotifyId = _fixture.CreateSpotifyId();
        var title = _fixture.CreateTitle();
        var length = _fixture.CreateDuration();
        var release = DomainTestFixture.UtcAtTime(-30, _fixture.CreateNonMidnightTimeOfDay());
        Episode Copy() => _fixture.CreateStoredEpisode(podcast, e =>
        {
            e.Title = title;
            e.Length = length;
            e.ReleaseUtc = release;
            EpisodeServicePresence.SetSpotifyIdentity(e, spotifyId);
        });

        // Act
        var lookup = Merger().FindMatch(podcast, Copy(), [Copy(), Copy()]);

        // Assert
        lookup.Should().Be(new EpisodeMatchLookup(null, true));
    }

    [Fact(DisplayName = "An episode with nothing stored to match is new, not ambiguous.")]
    public void nothing_to_match()
    {
        // Arrange
        var podcast = _fixture.CreatePodcast();
        var incoming = _fixture.CreateStoredEpisode(podcast);

        // Act
        var lookup = Merger().FindMatch(podcast, incoming, []);

        // Assert
        lookup.Should().Be(new EpisodeMatchLookup(null, false));
    }
}
