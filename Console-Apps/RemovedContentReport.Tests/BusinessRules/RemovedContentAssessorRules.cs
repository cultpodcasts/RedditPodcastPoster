using FluentAssertions;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RemovedContentReport.Detection;
using Xunit;

namespace RemovedContentReport.Tests.BusinessRules;

public class RemovedContentAssessorRules
{
    private readonly DomainTestFixture _fixture = new();

    private YouTubeUploadSignal Upload(YouTubeUploadState state, string? detail = null) =>
        new(_fixture.CreateYouTubeId(), state, detail);

    private EpisodeSignals Episode(
        IEnumerable<YouTubeUploadSignal>? youTube = null,
        ServiceState spotify = ServiceState.NoId,
        ServiceState apple = ServiceState.NoId,
        ThumbnailState thumbnail = ThumbnailState.NotChecked) =>
        new(
            _fixture.CreateGuid(),
            _fixture.CreateTitle(),
            DomainTestFixture.UtcDaysAgo(Math.Abs(_fixture.Create<int>() % 400)),
            (youTube ?? []).ToArray(),
            spotify,
            apple,
            thumbnail);

    private EpisodeSignals GoneOnYouTube(YouTubeUploadState state = YouTubeUploadState.NotReturned) =>
        Episode([Upload(state)]);

    private EpisodeSignals StillOnYouTube() => Episode([Upload(YouTubeUploadState.Available)]);

    [Fact(DisplayName =
        "A gone YouTube video is only partially unavailable when the item also holds a link on another service, " +
        "because that service is not checked and may still play it.")]
    public void a_link_on_another_service_is_held_and_unchecked()
    {
        // Arrange
        var episode = GoneOnYouTube() with { OtherServices = [_fixture.Create<string>()] };

        // Act
        var assessment = Single(RemovedContentAssessor.Assess([episode]));

        // Assert
        assessment.Verdict.Should().Be(RemovalVerdict.PartiallyUnavailable);
        assessment.Evidence.Should().Contain(e => e.Signal == episode.OtherServices![0]);
    }

    private static EpisodeAssessment Single(SeriesAssessment series) => series.Episodes.Should().ContainSingle().Subject;

    [Fact(DisplayName =
        "A YouTube-only episode whose video is not returned by videos.list is a likely-removed candidate with " +
        "strong evidence, because the API drops deleted and private videos from an id lookup.")]
    public void youtube_video_not_returned_is_a_strong_removed_signal()
    {
        // Arrange
        var episode = GoneOnYouTube();

        // Act
        var assessment = Single(RemovedContentAssessor.Assess([episode]));

        // Assert
        assessment.Verdict.Should().Be(RemovalVerdict.LikelyRemoved);
        assessment.Confidence.Should().Be(RemovalConfidence.Medium);
        assessment.Evidence.Should().Contain(e => e.Strength == EvidenceStrength.Strong && e.Signal == "YouTube");
    }

    [Fact(DisplayName =
        "A thumbnail that no longer serves an image is never a removal verdict on its own, because a wrong " +
        "thumbnail URL is a known false positive; it is recorded as weak evidence only.")]
    public void thumbnail_unusable_alone_is_never_a_removal_verdict()
    {
        // Arrange
        var episode = Episode([Upload(YouTubeUploadState.NotChecked)], thumbnail: ThumbnailState.Unusable);

        // Act
        var assessment = Single(RemovedContentAssessor.Assess([episode]));

        // Assert
        assessment.Verdict.Should().Be(RemovalVerdict.Unknown);
        assessment.Confidence.Should().Be(RemovalConfidence.None);
        assessment.Evidence.Should().Contain(e => e.Strength == EvidenceStrength.Weak);
        assessment.Evidence.Should().NotContain(e => e.Strength == EvidenceStrength.Strong);
    }

    [Fact(DisplayName =
        "An episode whose video is still available stays available when its thumbnail fails, because the wrong " +
        "thumbnail URL case must never be reported as a removal.")]
    public void available_video_with_failing_thumbnail_stays_available()
    {
        // Arrange
        var episode = Episode([Upload(YouTubeUploadState.Available)], thumbnail: ThumbnailState.Unusable);

        // Act
        var assessment = Single(RemovedContentAssessor.Assess([episode]));

        // Assert
        assessment.Verdict.Should().Be(RemovalVerdict.Available);
    }

    [Fact(DisplayName =
        "A failing thumbnail raises a not-returned video to high confidence, because a weak signal may " +
        "corroborate a strong one even though it can never stand alone.")]
    public void thumbnail_unusable_corroborates_a_strong_signal()
    {
        // Arrange
        var episode = Episode([Upload(YouTubeUploadState.NotReturned)], thumbnail: ThumbnailState.Unusable);

        // Act
        var assessment = Single(RemovedContentAssessor.Assess([episode]));

        // Assert
        assessment.Verdict.Should().Be(RemovalVerdict.LikelyRemoved);
        assessment.Confidence.Should().Be(RemovalConfidence.High);
    }

    [Fact(DisplayName =
        "A series where most conclusive episodes are unavailable is flagged a publisher purge and its " +
        "not-returned candidates are raised to high confidence, because a purge corroborates each item.")]
    public void series_where_most_episodes_are_unavailable_is_a_publisher_purge()
    {
        // Arrange
        var gone = Enumerable.Range(0, 5).Select(_ => GoneOnYouTube());
        var kept = Enumerable.Range(0, 1).Select(_ => StillOnYouTube());

        // Act
        var series = RemovedContentAssessor.Assess(gone.Concat(kept).ToArray());

        // Assert
        series.IsPublisherPurge.Should().BeTrue();
        series.LikelyRemoved.Should().Be(5);
        series.Episodes.Where(e => e.Verdict == RemovalVerdict.LikelyRemoved)
            .Should().OnlyContain(e => e.Confidence == RemovalConfidence.High);
    }

    [Fact(DisplayName =
        "A series where only a minority of episodes are unavailable is not a purge, because a few removals are " +
        "ordinary and keep their own medium confidence.")]
    public void series_with_a_minority_unavailable_is_not_a_purge()
    {
        // Arrange
        var episodes = Enumerable.Range(0, 7).Select(_ => StillOnYouTube()).Append(GoneOnYouTube()).ToArray();

        // Act
        var series = RemovedContentAssessor.Assess(episodes);

        // Assert
        series.IsPublisherPurge.Should().BeFalse();
        series.Episodes.Single(e => e.Verdict == RemovalVerdict.LikelyRemoved).Confidence
            .Should().Be(RemovalConfidence.Medium);
    }

    [Fact(DisplayName =
        "Exactly half of the conclusive episodes unavailable is not a purge, because the rule is MORE than half.")]
    public void exactly_half_unavailable_is_not_a_purge()
    {
        // Arrange
        var episodes = Enumerable.Range(0, 5).Select(_ => GoneOnYouTube())
            .Concat(Enumerable.Range(0, 5).Select(_ => StillOnYouTube())).ToArray();

        // Act
        var series = RemovedContentAssessor.Assess(episodes);

        // Assert
        series.RemovedShare.Should().Be(0.5);
        series.IsPublisherPurge.Should().BeFalse();
    }

    [Fact(DisplayName =
        "A tiny series with every episode unavailable is inconclusive rather than a purge, because a handful " +
        "of episodes is too few to call a pattern.")]
    public void tiny_series_is_inconclusive_not_a_purge()
    {
        // Arrange
        var episodes = Enumerable.Range(0, 3).Select(_ => GoneOnYouTube()).ToArray();

        // Act
        var series = RemovedContentAssessor.Assess(episodes);

        // Assert
        series.IsPublisherPurge.Should().BeFalse();
        series.IsInconclusive.Should().BeTrue();
        series.Episodes.Should().OnlyContain(e => e.Confidence == RemovalConfidence.Medium);
    }

    [Fact(DisplayName =
        "A private video and a deleted video are reported as what they are, because a curator judges them " +
        "differently: private may return and a deleted upload cannot.")]
    public void private_and_deleted_videos_are_reported_as_such()
    {
        // Arrange
        var privateEpisode = Episode([Upload(YouTubeUploadState.Private)]);
        var deletedEpisode = Episode([Upload(YouTubeUploadState.Deleted)]);

        // Act
        var series = RemovedContentAssessor.Assess([privateEpisode, deletedEpisode]);

        // Assert
        var priv = series.Episodes[0];
        var deleted = series.Episodes[1];
        priv.Evidence.Should().Contain(e => e.Strength == EvidenceStrength.Strong && e.Detail.Contains("private"));
        deleted.Evidence.Should().Contain(e => e.Strength == EvidenceStrength.Strong && e.Detail.Contains("deleted"));
        priv.Confidence.Should().Be(RemovalConfidence.Medium);
        deleted.Confidence.Should().Be(RemovalConfidence.High);
    }

    [Fact(DisplayName =
        "A Spotify or Apple lookup counts as a removal signal only when it said not-found, because an error or " +
        "rate limit says nothing about the item.")]
    public void spotify_and_apple_count_only_when_the_lookup_says_not_found()
    {
        // Arrange
        var notFound = Episode(spotify: ServiceState.Missing);
        var errored = Episode(spotify: ServiceState.Error);
        var appleErrored = Episode([Upload(YouTubeUploadState.NotReturned)], apple: ServiceState.Error);

        // Act
        var series = RemovedContentAssessor.Assess([notFound, errored, appleErrored]);

        // Assert
        series.Episodes[0].Verdict.Should().Be(RemovalVerdict.LikelyRemoved);
        series.Episodes[1].Verdict.Should().Be(RemovalVerdict.Unknown);
        series.Episodes[2].Verdict.Should().Be(RemovalVerdict.Unknown);
    }

    [Fact(DisplayName =
        "A YouTube error or exhausted quota yields Unknown, never a removal, because a failed call says nothing " +
        "about the video.")]
    public void errors_and_quota_exhaustion_yield_unknown()
    {
        // Arrange
        var episodes = Enumerable.Range(0, 6)
            .Select(_ => Episode([Upload(YouTubeUploadState.Error, "quota exhausted")])).ToArray();

        // Act
        var series = RemovedContentAssessor.Assess(episodes);

        // Assert
        series.Unknown.Should().Be(6);
        series.LikelyRemoved.Should().Be(0);
        series.IsPublisherPurge.Should().BeFalse();
        series.IsInconclusive.Should().BeTrue();
    }

    [Fact(DisplayName =
        "An episode with one unavailable upload and one available alternate stays available, because the " +
        "alternate is still a working YouTube link (RPP #1411).")]
    public void an_available_alternate_keeps_the_episode_available()
    {
        // Arrange
        var episode = Episode([Upload(YouTubeUploadState.NotReturned), Upload(YouTubeUploadState.Available)]);

        // Act
        var assessment = Single(RemovedContentAssessor.Assess([episode]));

        // Assert
        assessment.Verdict.Should().Be(RemovalVerdict.Available);
    }

    [Fact(DisplayName =
        "An episode still present on any held service is available even when another service says gone, because " +
        "a listener can still play it.")]
    public void a_present_service_keeps_the_episode_available()
    {
        // Arrange
        var episode = Episode([Upload(YouTubeUploadState.NotReturned)], spotify: ServiceState.Present);

        // Act
        var assessment = Single(RemovedContentAssessor.Assess([episode]));

        // Assert
        assessment.Verdict.Should().Be(RemovalVerdict.Available);
    }

    [Fact(DisplayName =
        "A video gone from YouTube while Spotify was not checked is partially unavailable, not likely removed, " +
        "because the unchecked service may still play it.")]
    public void youtube_gone_with_an_unchecked_service_is_partially_unavailable()
    {
        // Arrange
        var episode = Episode([Upload(YouTubeUploadState.NotReturned)], spotify: ServiceState.NotChecked);

        // Act
        var assessment = Single(RemovedContentAssessor.Assess([episode]));

        // Assert
        assessment.Verdict.Should().Be(RemovalVerdict.PartiallyUnavailable);
        assessment.Evidence.Should().Contain(e => e.Detail.Contains("not checked"));
    }

    [Fact(DisplayName =
        "An episode missing from every service it holds is likely removed with high confidence, because two " +
        "independent services agree.")]
    public void two_services_missing_is_high_confidence()
    {
        // Arrange
        var episode = Episode([Upload(YouTubeUploadState.NotReturned)], spotify: ServiceState.Missing);

        // Act
        var assessment = Single(RemovedContentAssessor.Assess([episode]));

        // Assert
        assessment.Verdict.Should().Be(RemovalVerdict.LikelyRemoved);
        assessment.Confidence.Should().Be(RemovalConfidence.High);
    }

    [Fact(DisplayName =
        "An episode holding no service id has nothing to check and is Unknown, because absence of an id is not " +
        "evidence of removal.")]
    public void no_service_id_is_unknown()
    {
        // Arrange
        var episode = Episode();

        // Act
        var assessment = Single(RemovedContentAssessor.Assess([episode]));

        // Assert
        assessment.Verdict.Should().Be(RemovalVerdict.Unknown);
    }

    [Fact(DisplayName =
        "A series whose YouTube videos are gone but whose episodes all hold an unchecked Spotify id is not a " +
        "purge, because only an episode gone from every held service counts and Spotify may still serve them.")]
    public void youtube_gone_with_unchecked_spotify_is_not_a_purge()
    {
        // Arrange
        var episodes = Enumerable.Range(0, 10)
            .Select(_ => Episode([Upload(YouTubeUploadState.NotReturned)], spotify: ServiceState.NotChecked))
            .ToArray();

        // Act
        var series = RemovedContentAssessor.Assess(episodes);

        // Assert
        series.PartiallyUnavailable.Should().Be(10);
        series.LikelyRemoved.Should().Be(0);
        series.YouTubeGoneShare.Should().Be(1.0);
        series.RemovedShare.Should().Be(0);
        series.IsPublisherPurge.Should().BeFalse();
    }

    [Fact(DisplayName =
        "A series with few conclusive episodes among many errored ones is inconclusive and not a purge, because " +
        "five verdicts out of twenty-five episodes say nothing about the series.")]
    public void unknown_dominating_the_series_is_inconclusive_not_a_purge()
    {
        // Arrange
        var episodes = Enumerable.Range(0, 5).Select(_ => GoneOnYouTube())
            .Concat(Enumerable.Range(0, 20).Select(_ => Episode([Upload(YouTubeUploadState.Error)])))
            .ToArray();

        // Act
        var series = RemovedContentAssessor.Assess(episodes);

        // Assert
        series.Conclusive.Should().Be(5);
        series.Unknown.Should().Be(20);
        series.IsInconclusive.Should().BeTrue();
        series.IsPublisherPurge.Should().BeFalse();
    }
}
