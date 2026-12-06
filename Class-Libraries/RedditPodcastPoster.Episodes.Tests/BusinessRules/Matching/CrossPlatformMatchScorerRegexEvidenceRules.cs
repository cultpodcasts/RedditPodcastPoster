using FluentAssertions;
using RedditPodcastPoster.Episodes.Matching;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.Models.Episodes;
using RedditPodcastPoster.Models.Podcasts;

namespace RedditPodcastPoster.Episodes.Tests.BusinessRules.Matching;

/// <summary>
/// #1675: a podcast's episode-match regex extracting the same number from both titles is title evidence in the
/// <see cref="CrossPlatformMatchScorer"/> score, never a bypass of it.
/// </summary>
public class CrossPlatformMatchScorerRegexEvidenceRules
{
    private const string Regex = @"(?i)\b(?:ep|episode)\s*#?\s*(?'episodematch'\d+)";
    private readonly DomainTestFixture _fixture = new();

    [Fact(DisplayName =
        "With the same regex number and agreeing durations the title slot scores, so a months-apart renumbered upload " +
        "reaches the threshold.")]
    public void Same_regex_number_and_agreeing_durations_score_as_title_evidence()
    {
        // Arrange
        var podcast = _fixture.CreatePodcast(p => p.EpisodeMatchRegex = Regex);
        var (youTube, audio) = CreatePair(podcast, "EP 6 - Alpha topic", "S1 EP 6: Beta words",
            TimeSpan.FromSeconds(3437), TimeSpan.FromSeconds(3409), audioDaysAgo: 200);

        // Act
        var score = CrossPlatformMatchScorer.Score(youTube, audio, podcast);

        // Assert
        score.Should().Be(
            CrossPlatformMatchScorer.DurationWithinBandPoints +
            CrossPlatformMatchScorer.WeakCatalogueReleasePoints +
            CrossPlatformMatchScorer.FuzzyTitlePoints);
        CrossPlatformMatchScorer.MeetsMatchThreshold(youTube, audio, podcast).Should().BeTrue();
    }

    [Theory(DisplayName =
        "The same regex number earns no title credit when the durations differ by more than 5% (a compilation or " +
        "replay), when a length is unknown, or when a part marker conflicts, so the score stays below the threshold.")]
    [InlineData("EP 6 - Alpha topic", "EP 6 - Beta words", 57 * 60, 3 * 3600)]
    [InlineData("EP 6 - Alpha topic", "EP 6 - Beta words", 57 * 60, 0)]
    [InlineData("EP 6 - Alpha topic Part 1", "EP 6 - Beta words Part 2", 57 * 60, 57 * 60)]
    public void Regex_number_alone_does_not_lift_a_weak_candidate(
        string youTubeTitle, string audioTitle, int youTubeSeconds, int audioSeconds)
    {
        // Arrange
        var podcast = _fixture.CreatePodcast(p => p.EpisodeMatchRegex = Regex);
        var (youTube, audio) = CreatePair(podcast, youTubeTitle, audioTitle,
            TimeSpan.FromSeconds(youTubeSeconds), TimeSpan.FromSeconds(audioSeconds), audioDaysAgo: 200);

        // Act
        var score = CrossPlatformMatchScorer.Score(youTube, audio, podcast);

        // Assert
        score.Should().BeLessThan(CrossPlatformMatchScorer.MatchThreshold);
    }

    [Fact(DisplayName =
        "A podcast without an episode-match regex gets no credit from equal numbers in the titles.")]
    public void Without_a_regex_equal_numbers_score_nothing()
    {
        // Arrange
        var podcast = _fixture.CreatePodcast(p => p.EpisodeMatchRegex = string.Empty);
        var (youTube, audio) = CreatePair(podcast, "EP 6 - Alpha topic", "EP 6 - Beta words",
            TimeSpan.FromSeconds(3437), TimeSpan.FromSeconds(3409), audioDaysAgo: 200);

        // Act
        var score = CrossPlatformMatchScorer.Score(youTube, audio, podcast);

        // Assert
        score.Should().Be(
            CrossPlatformMatchScorer.DurationWithinBandPoints + CrossPlatformMatchScorer.WeakCatalogueReleasePoints);
    }

    private (Episode YouTube, Episode Audio) CreatePair(
        Podcast podcast, string youTubeTitle, string audioTitle, TimeSpan youTubeLength, TimeSpan audioLength,
        int audioDaysAgo)
    {
        var youTube = _fixture.CreateStoredEpisodeWithYouTubeOnly(
            podcast, DomainTestFixture.UtcDaysAgo(1), youTubeLength, youTubeTitle);
        var audio = _fixture.CreateSpotifyCatalogueEpisode(b => b
            .WithTitle(audioTitle)
            .WithRelease(DomainTestFixture.UtcDaysAgo(audioDaysAgo))
            .WithDuration(audioLength));
        return (youTube, audio);
    }
}