using FluentAssertions;
using RedditPodcastPoster.Episodes.Matching;

namespace RedditPodcastPoster.Episodes.Tests.BusinessRules.Matching;

/// <summary>#1888: the one definition of republished-audio evidence (URL submit only; the indexer follow-up is #1889).</summary>
public class RepublishedAudioMatchRules
{
    private const string Name = "Scott Carney Investigates";
    private static readonly TimeSpan Video = new(0, 25, 33);
    private static readonly TimeSpan Audio = new(0, 25, 6);

    [Fact(DisplayName =
        "A leading ordinal and a case difference do not stop two equal title stems from being the same episode " +
        "when both durations are known and within the cross-platform band.")]
    public void Equal_stems_apart_from_ordinal_and_case_match()
    {
        // Arrange
        // Act
        var result = RepublishedAudioMatch.IsSameEpisode(
            "48. The Brainwashing Cult of Joe Dispenza", Video, "The brainwashing cult of Joe Dispenza", Audio, Name);

        // Assert
        result.Should().BeTrue();
    }

    [Theory(DisplayName =
        "An unknown (zero) duration on either side is never a match, because without both lengths nothing " +
        "stands in for the release window.")]
    [InlineData(0, 1506)]
    [InlineData(1533, 0)]
    public void Unknown_duration_never_matches(int youTubeSeconds, int audioSeconds)
    {
        // Arrange
        // Act
        var result = RepublishedAudioMatch.IsSameEpisode(
            "The brainwashing cult of Joe Dispenza", TimeSpan.FromSeconds(youTubeSeconds),
            "The brainwashing cult of Joe Dispenza", TimeSpan.FromSeconds(audioSeconds), Name);

        // Assert
        result.Should().BeFalse();
    }

    [Fact(DisplayName =
        "Durations further apart than the greater of 2 minutes or 3% are never a match, even with an equal stem.")]
    public void Durations_outside_the_tight_band_do_not_match()
    {
        // Arrange
        // Act
        var result = RepublishedAudioMatch.IsSameEpisode(
            "The brainwashing cult of Joe Dispenza", Video,
            "The brainwashing cult of Joe Dispenza", Video + TimeSpan.FromMinutes(6), Name);

        // Assert
        result.Should().BeFalse();
    }

    [Fact(DisplayName =
        "A stem shorter than three words never identifies an episode, so a recurring short title does not match.")]
    public void A_short_stem_does_not_match()
    {
        // Arrange
        // Act
        var result = RepublishedAudioMatch.IsSameEpisode("12. Bonus Episode", Video, "Bonus episode", Audio, Name);

        // Assert
        result.Should().BeFalse();
    }

    [Fact(DisplayName =
        "Two different leading ordinals are never the same episode, even with an equal stem and equal durations.")]
    public void Different_ordinals_do_not_match()
    {
        // Arrange
        // Act
        var result = RepublishedAudioMatch.IsSameEpisode(
            "48. The brainwashing cult of Joe Dispenza", Video, "49. The brainwashing cult of Joe Dispenza", Audio,
            Name);

        // Assert
        result.Should().BeFalse();
    }

    [Fact(DisplayName =
        "A leading ordinal on one side only is accepted by design (\"2024 - Year in Review\" matches " +
        "\"Year in Review\"), because an unnumbered side carries no number that could differ.")]
    public void A_one_sided_leading_ordinal_matches()
    {
        // Arrange
        // Act
        var result = RepublishedAudioMatch.IsSameEpisode(
            "2024 - Year in Review", Video, "Year in Review", Audio, Name);

        // Assert
        result.Should().BeTrue();
    }
}
