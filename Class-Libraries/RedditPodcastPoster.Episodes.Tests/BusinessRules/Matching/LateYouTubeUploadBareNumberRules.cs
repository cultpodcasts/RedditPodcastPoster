using FluentAssertions;
using RedditPodcastPoster.Episodes.Matching;
using RedditPodcastPoster.Episodes.TestSupport;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.Models.Episodes;
using RedditPodcastPoster.Models.Podcasts;

namespace RedditPodcastPoster.Episodes.Tests.BusinessRules.Matching;

/// <summary>
/// #2202: Background Briefing numbers the audio with a bare leading number ("02 ...") and the video, uploaded 59 days
/// later, "Episode Two". The titles are the verbatim public values of the incident; releases are relative to now with
/// the incident's gap.
/// </summary>
public class LateYouTubeUploadBareNumberRules
{
    private const string PodcastName = "Background Briefing";
    private const string AudioTitle = "02 The Unbreakable Cult | The recruiter";

    private const string YouTubeTitle =
        "The Unbreakable Cult Episode Two | The recruiter | Background Briefing investigation";

    private static readonly TimeSpan AudioLength = new(0, 33, 34);
    private static readonly TimeSpan YouTubeLength = new(0, 33, 35);
    private static readonly TimeSpan Gap = TimeSpan.FromDays(59);

    private readonly DomainTestFixture _fixture = new();
    private readonly EpisodeMerger _merger = EpisodeDomainTestServices.CreateMerger();

    private Podcast Podcast() => _fixture.CreatePodcast(p => p.Name = PodcastName);

    private Episode StoredAudio(Podcast podcast, string title)
    {
        var spotifyId = _fixture.CreateSpotifyId();
        var appleId = _fixture.CreateAppleId();
        return _fixture.BuildEpisode()
            .WithPodcast(podcast)
            .WithTitle(title)
            .WithRelease(DateTime.UtcNow.Date - Gap)
            .WithLength(AudioLength)
            .WithSpotify(spotifyId, _fixture.DefaultSpotifyUrl(spotifyId))
            .WithApple(appleId, _fixture.DefaultAppleUrl(appleId))
            .Customize(e => e.Subjects = [])
            .Create();
    }

    private Episode IncomingYouTube(string youTubeId, string title) =>
        _fixture.CreateYouTubeCatalogueEpisode(b => b
            .WithYouTubeId(youTubeId)
            .WithTitle(title)
            .WithRelease(DateTime.UtcNow.Date)
            .WithDuration(YouTubeLength));

    [Fact(DisplayName =
        "A late YouTube upload titled 'Episode Two' enriches the stored audio episode numbered with a bare leading " +
        "'02', when the rest of the title and the duration agree (#2202).")]
    public void bare_leading_number_matches_the_episode_marker()
    {
        // Arrange
        var podcast = Podcast();
        var stored = StoredAudio(podcast, AudioTitle);
        var youTubeId = _fixture.CreateYouTubeId();

        // Act
        var result = _merger.MergeEpisodes(podcast, [stored], [IncomingYouTube(youTubeId, YouTubeTitle)]);

        // Assert
        result.AddedEpisodes.Should().BeEmpty();
        result.MergedEpisodes.Should().ContainSingle();
        EpisodeServicePresence.YouTubeEpisodeId(stored).Should().Be(youTubeId);
    }

    [Theory(DisplayName =
        "A bare leading number that differs from the other title's Episode N, or a different title stem, is not the " +
        "same episode (#2202).")]
    [InlineData("03 The Unbreakable Cult | The recruiter")]
    [InlineData("02 Inside the harbour fire | What the inquiry found")]
    public void other_number_or_stem_does_not_match(string audioTitle)
    {
        // Arrange
        var podcast = Podcast();
        var stored = StoredAudio(podcast, audioTitle);
        // Outside the ten seconds that would make the shared number a second clue (#2298).
        stored.Length += TimeSpan.FromMinutes(1);

        // Act
        var result = _merger.MergeEpisodes(
            podcast, [stored], [IncomingYouTube(_fixture.CreateYouTubeId(), YouTubeTitle)]);

        // Assert
        result.AddedEpisodes.Should().ContainSingle();
        EpisodeServicePresence.YouTubeEpisodeId(stored).Should().BeNullOrEmpty();
    }

    [Fact(DisplayName =
        "A bare leading number is not an episode number anywhere else: two titles that both lack an Episode N " +
        "marker are not matched by it (#2202).")]
    public void bare_numbers_on_both_sides_are_not_markers()
    {
        // Arrange
        var other = "02 The Unbreakable Cult | The recruiter | investigation";

        // Act
        var same = LateYouTubeUploadMatch.IsSameEpisode(AudioTitle, AudioLength, other, YouTubeLength, PodcastName);
        var markers = EpisodeTitlePartMarkers.Episodes(AudioTitle);

        // Assert
        same.Should().BeFalse();
        markers.Should().BeEmpty();
    }
}
