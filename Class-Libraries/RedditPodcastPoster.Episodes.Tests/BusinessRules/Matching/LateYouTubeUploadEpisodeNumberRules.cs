using FluentAssertions;
using RedditPodcastPoster.Episodes.Matching;
using RedditPodcastPoster.Episodes.TestSupport;
using RedditPodcastPoster.Episodes.TestSupport.Assertions;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.Models.Episodes;
using RedditPodcastPoster.Models.Podcasts;

namespace RedditPodcastPoster.Episodes.Tests.BusinessRules.Matching;

/// <summary>
/// #1806: The Cult on the Cape episode 44 was stored from Spotify and Apple on 22 Sep 2026; the channel
/// uploaded the video on 13 Dec 2026, 82 days later. The 14-day / one-day release windows cannot hold for a
/// late upload, so the indexer added a YouTube-only duplicate. A shared <c>Episode N</c> marker, the same
/// title stem and a duration inside the YouTube-audio band are the evidence for such a pair. The fixtures
/// below are the verbatim public values of the incident; dates are fixed on purpose because the rule must
/// hold for any release gap.
/// </summary>
public class LateYouTubeUploadEpisodeNumberRules
{
    private const string PodcastName = "The Cult on the Cape";
    private const string AudioTitle = "Episode 44 Stories from the Stand";
    private const string YouTubeTitle = "The Cult on the Cape | Episode 44 - Stories from the Stand";

    private static readonly DateTime AudioRelease = new(2026, 9, 22, 10, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime YouTubeRelease = new(2026, 12, 13, 21, 3, 17, DateTimeKind.Utc);
    private static readonly TimeSpan AudioLength = new(0, 32, 37);
    private static readonly TimeSpan YouTubeLength = new(0, 32, 38);

    private readonly DomainTestFixture _fixture = new();
    private readonly EpisodeMerger _merger = EpisodeDomainTestServices.CreateMerger();
    private readonly IEpisodePlatformMatcher _matcher = EpisodeDomainTestServices.CreatePlatformMatcher();

    [Fact(DisplayName =
        "When a YouTube video is uploaded months after the audio episode and carries the same Episode N number, " +
        "the same title stem and a duration within the YouTube-audio band, it enriches the stored audio episode " +
        "instead of being added as a new episode, on a podcast with no episode-match regex.")]
    public void Late_youtube_upload_with_same_episode_number_enriches_stored_audio_episode()
    {
        // Arrange
        var podcast = Podcast();
        var stored = StoredAudio(podcast, AudioTitle, AudioLength);
        var storedSpotifyId = EpisodeServicePresence.SpotifyEpisodeId(stored);
        var storedAppleId = EpisodeServicePresence.AppleEpisodeId(stored);
        var youTubeId = _fixture.CreateYouTubeId();
        var discovered = IncomingYouTube(youTubeId, YouTubeTitle, YouTubeLength);

        // Act
        var result = _merger.MergeEpisodes(podcast, [stored], [discovered]);

        // Assert
        result.AddedEpisodes.Should().BeEmpty();
        result.MergedEpisodes.Should().ContainSingle();
        result.MergedEpisodes.Single().Existing.Id.Should().Be(stored.Id);
        EpisodeServicePresence.YouTubeEpisodeId(stored).Should().Be(youTubeId);
        EpisodeServicePresence.SpotifyEpisodeId(stored).Should().Be(storedSpotifyId);
        EpisodeServicePresence.AppleEpisodeId(stored).Should().Be(storedAppleId);
        stored.ReleaseUtc.Should().Be(AudioRelease, "the audio release stays the episode's release");
    }

    [Fact(DisplayName =
        "A late YouTube upload with the same Episode N, title stem and in-band duration is a heuristic match, " +
        "never a certain one, because the merge scorer must still be able to reject a weak pair.")]
    public void Late_youtube_upload_is_a_heuristic_match_not_a_certain_one()
    {
        // Arrange
        var podcast = Podcast();
        var stored = StoredAudio(podcast, AudioTitle, AudioLength);
        var discovered = IncomingYouTube(_fixture.CreateYouTubeId(), YouTubeTitle, YouTubeLength);

        // Act
        var kind = _matcher.Classify(stored, discovered, episodeMatchRegex: null, podcast, [stored]);

        // Assert
        kind.Should().Be(EpisodeMatchKind.Heuristic);
    }

    [Fact(DisplayName =
        "A late YouTube upload still enriches the stored audio episode when the podcast has an episode-match regex " +
        "that does not extract a number from these titles, because no regex decision applies.")]
    public void Late_youtube_upload_merges_when_a_podcast_regex_has_no_say()
    {
        // Arrange
        var podcast = Podcast();
        podcast.EpisodeMatchRegex = @"#(?'episodematch'\d+)\s";
        var stored = StoredAudio(podcast, AudioTitle, AudioLength);
        var discovered = IncomingYouTube(_fixture.CreateYouTubeId(), YouTubeTitle, YouTubeLength);

        // Act
        var result = _merger.MergeEpisodes(podcast, [stored], [discovered]);

        // Assert
        result.AddedEpisodes.Should().BeEmpty();
        result.MergedEpisodes.Should().ContainSingle();
    }

    [Fact(DisplayName =
        "A late YouTube upload with a different Episode N number is added as a new episode, " +
        "because two numbered episodes of one show are never the same episode.")]
    public void Late_youtube_upload_with_a_different_episode_number_is_not_merged()
    {
        // Arrange
        var podcast = Podcast();
        var stored = StoredAudio(podcast, AudioTitle, AudioLength);
        var discovered = IncomingYouTube(
            _fixture.CreateYouTubeId(), "The Cult on the Cape | Episode 45 - Stories from the Stand", YouTubeLength);

        // Act
        var result = _merger.MergeEpisodes(podcast, [stored], [discovered]);

        // Assert
        result.MergedEpisodes.Should().BeEmpty();
        result.AddedEpisodes.Should().ContainSingle();
        EpisodeServicePresence.YouTubeEpisodeId(stored).Should().BeNull();
    }

    [Fact(DisplayName =
        "A late YouTube upload with the same Episode N but a different title stem is added as a new episode, " +
        "because the number alone does not identify an episode (another season reuses it).")]
    public void Late_youtube_upload_with_the_same_number_and_a_different_stem_is_not_merged()
    {
        // Arrange
        var podcast = Podcast();
        var stored = StoredAudio(podcast, AudioTitle, AudioLength);
        var discovered = IncomingYouTube(
            _fixture.CreateYouTubeId(), "The Cult on the Cape | Episode 44 - Gardening Basics Revisited",
            YouTubeLength);

        // Act
        var result = _merger.MergeEpisodes(podcast, [stored], [discovered]);

        // Assert
        result.MergedEpisodes.Should().BeEmpty();
        result.AddedEpisodes.Should().ContainSingle();
    }

    [Fact(DisplayName =
        "A late YouTube upload with the same Episode N and title stem but a duration far outside the " +
        "YouTube-audio band is added as a new episode, because a compilation or live replay is not the audio.")]
    public void Late_youtube_upload_with_a_duration_outside_the_band_is_not_merged()
    {
        // Arrange
        var podcast = Podcast();
        var stored = StoredAudio(podcast, AudioTitle, AudioLength);
        var discovered = IncomingYouTube(
            _fixture.CreateYouTubeId(), YouTubeTitle, AudioLength + TimeSpan.FromMinutes(20));

        // Act
        var result = _merger.MergeEpisodes(podcast, [stored], [discovered]);

        // Assert
        result.MergedEpisodes.Should().BeEmpty();
        result.AddedEpisodes.Should().ContainSingle();
    }

    [Fact(DisplayName =
        "A late YouTube upload of Part 1 does not enrich the stored Part 2 of the same numbered episode, " +
        "because a different part is a different episode.")]
    public void Late_youtube_upload_with_a_different_part_is_not_merged()
    {
        // Arrange
        var podcast = Podcast();
        var stored = StoredAudio(podcast, "Episode 44 Stories from the Stand Part 2", AudioLength);
        var discovered = IncomingYouTube(
            _fixture.CreateYouTubeId(), "The Cult on the Cape | Episode 44 - Stories from the Stand Part 1",
            YouTubeLength);

        // Act
        var result = _merger.MergeEpisodes(podcast, [stored], [discovered]);

        // Assert
        result.MergedEpisodes.Should().BeEmpty();
        result.AddedEpisodes.Should().ContainSingle();
    }

    [Fact(DisplayName =
        "A late YouTube upload does not enrich a stored episode that already holds a different YouTube video, " +
        "because that episode already has its video and the upload is another one.")]
    public void Late_youtube_upload_is_not_merged_onto_an_episode_holding_a_different_youtube_id()
    {
        // Arrange
        var podcast = Podcast();
        var heldYouTubeId = _fixture.CreateYouTubeId();
        var stored = StoredAudio(podcast, AudioTitle, AudioLength);
        EpisodeServicePresence.SetYouTubeIdentity(stored, heldYouTubeId);
        var discovered = IncomingYouTube(_fixture.CreateYouTubeId(), YouTubeTitle, YouTubeLength);

        // Act
        var result = _merger.MergeEpisodes(podcast, [stored], [discovered]);

        // Assert
        result.MergedEpisodes.Should().BeEmpty();
        result.AddedEpisodes.Should().ContainSingle();
        EpisodeServicePresence.YouTubeEpisodeId(stored).Should().Be(heldYouTubeId);
    }

    [Fact(DisplayName =
        "When two stored audio episodes carry the same Episode N, title stem and duration, a late YouTube upload " +
        "is attached to neither, because an ambiguous pair must not guess.")]
    public void Late_youtube_upload_matching_two_stored_episodes_is_attached_to_neither()
    {
        // Arrange
        var podcast = Podcast();
        var first = StoredAudio(podcast, AudioTitle, AudioLength);
        var second = StoredAudio(podcast, AudioTitle + " ", AudioLength, AudioRelease.AddDays(-365));
        var discovered = IncomingYouTube(_fixture.CreateYouTubeId(), YouTubeTitle, YouTubeLength);

        // Act
        var result = _merger.MergeEpisodes(podcast, [first, second], [discovered]);

        // Assert
        result.MergedEpisodes.Should().BeEmpty();
        EpisodeServicePresence.YouTubeEpisodeId(first).Should().BeNull();
        EpisodeServicePresence.YouTubeEpisodeId(second).Should().BeNull();
    }

    [Fact(DisplayName =
        "A YouTube upload with no Episode N marker and a duration more than five seconds from the audio is not " +
        "matched after a long release gap: the wider late-upload band needs a shared episode number (#2298).")]
    public void Late_youtube_upload_without_an_episode_marker_is_not_merged()
    {
        // Arrange
        var podcast = Podcast();
        var stored = StoredAudio(podcast, "Stories from the Stand", AudioLength);
        var discovered = IncomingYouTube(
            _fixture.CreateYouTubeId(), "Stories from the Stand", AudioLength.Add(TimeSpan.FromSeconds(30)));

        // Act
        var result = _merger.MergeEpisodes(podcast, [stored], [discovered]);

        // Assert
        result.MergedEpisodes.Should().BeEmpty();
        result.AddedEpisodes.Should().ContainSingle();
    }

    [Fact(DisplayName =
        "The Episode N marker helper treats 'Episode 44' and 'The Cult on the Cape | Episode 44 - X' as the same " +
        "number, and 'Episode 44' with 'Episode 45' or with 'Part' differences as not the same.")]
    public void Marker_helper_defines_the_same_episode_number()
    {
        // Arrange
        var pairs = new (string Left, string Right, bool Same)[]
        {
            (AudioTitle, YouTubeTitle, true),
            ("Ep. 7: A", "EPISODE 7 - A", true),
            ("Episode 44 A", "Episode 45 A", false),
            ("A", "Episode 44 A", false),
            ("Episode 44 A Part 1", "Episode 44 A Part 2", false)
        };

        // Act
        var actual = pairs.Select(p => EpisodeTitlePartMarkers.SameEpisodeNumber(p.Left, p.Right)).ToArray();

        // Assert
        actual.Should().Equal(pairs.Select(p => p.Same));
    }

    private Podcast Podcast() => _fixture.CreatePodcast(p => p.Name = PodcastName);

    private Episode StoredAudio(Podcast podcast, string title, TimeSpan length, DateTime? release = null)
    {
        var spotifyId = _fixture.CreateSpotifyId();
        var appleId = _fixture.CreateAppleId();
        return _fixture.BuildEpisode()
            .WithPodcast(podcast)
            .WithTitle(title)
            .WithRelease(release ?? AudioRelease)
            .WithLength(length)
            .WithSpotify(spotifyId, _fixture.DefaultSpotifyUrl(spotifyId))
            .WithApple(appleId, _fixture.DefaultAppleUrl(appleId))
            .Customize(e => e.Subjects = [])
            .Create();
    }

    private Episode IncomingYouTube(string youTubeId, string title, TimeSpan length) =>
        _fixture.CreateYouTubeCatalogueEpisode(b => b
            .WithYouTubeId(youTubeId)
            .WithTitle(title)
            .WithRelease(YouTubeRelease)
            .WithDuration(length));
}
