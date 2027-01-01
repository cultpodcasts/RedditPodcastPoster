using RedditPodcastPoster.Models.Episodes;
using RedditPodcastPoster.Models.Podcasts;

namespace RedditPodcastPoster.Episodes.Matching;

public static class EpisodeReleaseTolerance
{
    public static readonly TimeSpan SameReleaseThreshold = TimeSpan.FromHours(3);
    public static readonly TimeSpan YouTubePublishDelayMatchThreshold = TimeSpan.FromDays(1);

    /// <summary>
    /// High-confidence signal: incoming YouTube publish is within the delay-alignment window of audio release + offset.
    /// </summary>
    public static bool IsYouTubePublishDelayAligned(
        DateTime audioRelease,
        DateTime youTubeRelease,
        TimeSpan publishingDelay)
    {
        if (publishingDelay == TimeSpan.Zero)
        {
            return false;
        }

        var expectedPublish = audioRelease.Add(publishingDelay);
        return Math.Abs((youTubeRelease - expectedPublish).Ticks) < YouTubePublishDelayMatchThreshold.Ticks;
    }

    /// <summary>
    /// Moderate-confidence signal: audio and YouTube publishes share a calendar day (offset informs expectation, not a hard gate).
    /// </summary>
    public static bool AreCrossPlatformReleasesOnSameCalendarDay(
        DateTime audioRelease,
        DateTime youTubeRelease) =>
        DateOnly.FromDateTime(audioRelease) == DateOnly.FromDateTime(youTubeRelease);

    public const int YouTubeReleaseAuthoritySpotifyCatalogueDayTolerance = 5;
    public static readonly TimeSpan YouTubeAuthorityToAudioReleaseConsiderationThreshold = TimeSpan.FromDays(14);
    private static readonly TimeSpan YouTubeReleaseAuthorityEnrichmentLookahead = TimeSpan.FromDays(14);

    /// <summary>
    /// Tick band returned by <see cref="GetToleranceTicks"/> for catalogue parents (news/TV) when
    /// <see cref="Podcast.CatalogueParentSameTitleMatching"/> is set and publishing delay is zero.
    /// <see cref="SpotifyCatalogueReleaseMatches"/> treats the calendar-day gate as authoritative for those
    /// podcasts and does not apply this band across days — a Spotify date-only midnight on D+1 must not match
    /// a late Day-D report even when the absolute gap is under 3h (#1161).
    /// </summary>
    public static readonly TimeSpan CatalogueParentSameTitleReleaseTolerance = SameReleaseThreshold;

    public static long GetToleranceTicks(PodcastBase podcast, TimeSpan episodeLength)
    {
        var delay = podcast.YouTubePublishingDelay();
        if (delay == TimeSpan.Zero)
        {
            return podcast.CatalogueParentSameTitleMatching
                ? CatalogueParentSameTitleReleaseTolerance.Ticks
                : YouTubeAuthorityToAudioReleaseConsiderationThreshold.Ticks;
        }

        if (delay.Ticks < 0)
        {
            return YouTubePublishDelayMatchThreshold.Add(SameReleaseThreshold).Ticks;
        }

        if (podcast.ReleaseAuthority == Service.YouTube)
        {
            var tolerance = TimeSpan.FromTicks(delay.Ticks * 2).Add(SameReleaseThreshold);
            if (episodeLength > TimeSpan.Zero)
            {
                tolerance = tolerance.Add(episodeLength);
            }

            return tolerance.Ticks;
        }

        return YouTubeAuthorityToAudioReleaseConsiderationThreshold.Ticks;
    }

    public static long GetToleranceTicks(
        PodcastBase? podcast,
        TimeSpan episodeLength,
        TimeSpan? youTubePublishingDelay,
        Service? releaseAuthority)
    {
        if (podcast != null)
        {
            return GetToleranceTicks(podcast, episodeLength);
        }

        if (youTubePublishingDelay is not { } delay || delay == TimeSpan.Zero)
        {
            return YouTubeAuthorityToAudioReleaseConsiderationThreshold.Ticks;
        }

        if (delay.Ticks < 0)
        {
            return YouTubePublishDelayMatchThreshold.Add(SameReleaseThreshold).Ticks;
        }

        if (releaseAuthority == Service.YouTube)
        {
            var tolerance = TimeSpan.FromTicks(delay.Ticks * 2).Add(SameReleaseThreshold);
            if (episodeLength > TimeSpan.Zero)
            {
                tolerance = tolerance.Add(episodeLength);
            }

            return tolerance.Ticks;
        }

        return YouTubeAuthorityToAudioReleaseConsiderationThreshold.Ticks;
    }

    public static int GetSpotifyCatalogueDayTolerance(PodcastBase? podcast)
    {
        if (podcast is { CatalogueParentSameTitleMatching: true })
        {
            // Same UTC calendar day only — reused news titles must not attach to yesterday's audio (#1161).
            return 0;
        }

        return podcast is { ReleaseAuthority: Service.YouTube } && podcast.YouTubePublishingDelay().Ticks < 0
            ? YouTubeReleaseAuthoritySpotifyCatalogueDayTolerance
            : 1;
    }

    /// <summary>
    /// Band around the expected release of the service being matched. A submit looks here
    /// instead of paging from that date through to now.
    /// </summary>
    public static (DateTime Start, DateTime End) GetSubmitMatchBand(DateTime expectedRelease)
    {
        var day = expectedRelease.Date;
        return (
            day.Subtract(YouTubeAuthorityToAudioReleaseConsiderationThreshold),
            day.Add(YouTubeReleaseAuthorityEnrichmentLookahead));
    }

    public static bool IsInSubmitMatchBand(DateTime candidateRelease, DateTime expectedRelease)
    {
        var band = GetSubmitMatchBand(expectedRelease);
        var day = candidateRelease.Date;
        return day >= band.Start && day <= band.End;
    }

    /// <summary>
    /// Spotify catalogue releases are date-only (midnight UTC) and often land one or more calendar days
    /// before the indexing <paramref name="indexingReleasedSince"/> floor derived from YouTube publish.
    /// Widen the Spotify fetch window to match <see cref="GetToleranceTicks"/> acceptance so enrichment
    /// candidates are not filtered out of <c>PaginateEpisodes</c> before the matcher runs.
    /// </summary>
    public static DateTime? GetSpotifyCatalogueFetchReleasedSince(DateTime? indexingReleasedSince)
    {
        if (!indexingReleasedSince.HasValue)
        {
            return null;
        }

        return indexingReleasedSince.Value.Date.Subtract(YouTubeAuthorityToAudioReleaseConsiderationThreshold);
    }

    public static bool SpotifyCatalogueReleaseMatches(DateTime spotifyCatalogueRelease, DateTime expectedRelease) =>
        SpotifyCatalogueReleaseMatches(spotifyCatalogueRelease, expectedRelease, toleranceTicks: 0, podcast: null);

    public static bool SpotifyCatalogueReleaseMatches(
        DateTime spotifyCatalogueRelease,
        DateTime expectedRelease,
        long toleranceTicks) =>
        SpotifyCatalogueReleaseMatches(spotifyCatalogueRelease, expectedRelease, toleranceTicks, podcast: null);

    public static bool SpotifyCatalogueReleaseMatches(
        DateTime spotifyCatalogueRelease,
        DateTime expectedRelease,
        long toleranceTicks,
        PodcastBase? podcast)
    {
        var dayTolerance = GetSpotifyCatalogueDayTolerance(podcast);
        var spotifyDate = DateOnly.FromDateTime(spotifyCatalogueRelease);
        var expectedDate = DateOnly.FromDateTime(expectedRelease);
        if (Math.Abs(expectedDate.DayNumber - spotifyDate.DayNumber) <= dayTolerance)
        {
            return true;
        }

        // Negative delay = YouTube first, audio later at ~|delay|. Audio often lands early
        // (between YouTube publish and the configured expectation). Accept that band so
        // catalogue/merge do not miss real pairs when |actual delay| < |configured delay|.
        if (IsAudioWithinNegativeDelayYouTubeToExpectedWindow(
                spotifyCatalogueRelease,
                expectedRelease,
                podcast,
                dayTolerance))
        {
            return true;
        }

        // Catalogue parents: day gate is authoritative — do not bridge calendar days with the tick band (#1161).
        if (podcast is { CatalogueParentSameTitleMatching: true })
        {
            return false;
        }

        return Math.Abs((spotifyCatalogueRelease - expectedRelease).Ticks) < toleranceTicks;
    }

    /// <summary>
    /// For YouTube-authority podcasts with negative publishing delay, <paramref name="expectedRelease"/>
    /// is audio Γëê YouTube ΓêÆ delay. Accept catalogue audio from the inferred YouTube day through
    /// expected audio + day tolerance (early-within-configured-delay).
    /// </summary>
    public static bool IsAudioWithinNegativeDelayYouTubeToExpectedWindow(
        DateTime audioCatalogueRelease,
        DateTime expectedAudioRelease,
        PodcastBase? podcast,
        int? dayTolerance = null)
    {
        if (podcast is not { ReleaseAuthority: Service.YouTube })
        {
            return false;
        }

        var delay = podcast.YouTubePublishingDelay();
        if (delay.Ticks >= 0)
        {
            return false;
        }

        var tol = dayTolerance ?? GetSpotifyCatalogueDayTolerance(podcast);
        // expected = youtube - delay ΓçÆ youtube = expected + delay (delay &lt; 0).
        var youTubeDate = DateOnly.FromDateTime(expectedAudioRelease.Add(delay));
        var audioDate = DateOnly.FromDateTime(audioCatalogueRelease);
        var expectedDate = DateOnly.FromDateTime(expectedAudioRelease);
        return audioDate >= youTubeDate &&
               audioDate.DayNumber <= expectedDate.DayNumber + tol;
    }

    /// <summary>
    /// Shared calendar-day catalogue alignment for Apple and Spotify audio lookups
    /// (offset-adjusted expected audio release vs catalogue item release).
    /// </summary>
    public static bool AudioCatalogueReleaseMatches(
        DateTime catalogueRelease,
        DateTime expectedRelease,
        long toleranceTicks,
        PodcastBase? podcast) =>
        SpotifyCatalogueReleaseMatches(catalogueRelease, expectedRelease, toleranceTicks, podcast);

    public static DateTime GetAudioReleaseForPlatformLookup(PodcastBase podcast, Episode episode)
    {
        var delay = podcast.YouTubePublishingDelay();
        if (delay == TimeSpan.Zero)
        {
            return episode.ReleaseUtc;
        }

        if (podcast.ReleaseAuthority == Service.YouTube)
        {
            return episode.ReleaseUtc - delay;
        }

        // Release is still YouTube-shaped only while the release-authority audio id is missing.
        if (HasYouTubeIdentity(episode) &&
            IsReleaseAuthorityAudioIdentityMissing(podcast, episode) &&
            HasAudioPlatformConfigured(podcast))
        {
            return episode.ReleaseUtc - delay;
        }

        return episode.ReleaseUtc;
    }

    public static DateTime GetAudioReleaseForPlatformLookup(
        PodcastBase podcast,
        DateTime release,
        bool episodeHasYouTubeIdentity)
    {
        var delay = podcast.YouTubePublishingDelay();
        if (delay == TimeSpan.Zero)
        {
            return release;
        }

        if (podcast.ReleaseAuthority == Service.YouTube)
        {
            return release - delay;
        }

        if (episodeHasYouTubeIdentity && HasAudioPlatformConfigured(podcast))
        {
            return release - delay;
        }

        return release;
    }

    public static bool ShouldPreserveYouTubeAuthoritativeRelease(PodcastBase podcast, Episode episode) =>
        podcast.ReleaseAuthority == Service.YouTube && HasYouTubeIdentity(episode);

    public static bool ShouldEnrichDespiteReleaseWindow(Episode episode, PodcastBase podcast)
    {
        var delay = podcast.YouTubePublishingDelay();
        if (podcast.ReleaseAuthority != Service.YouTube || delay.Ticks >= 0)
        {
            return false;
        }

        if (!HasYouTubeIdentity(episode) || !EpisodeMissingConfiguredPlatformIds(episode, podcast))
        {
            return false;
        }

        var expectedAudioRelease = GetAudioReleaseForPlatformLookup(podcast, episode);
        // Start from the YouTube release (not only near expected audio): audio frequently arrives
        // early within the configured |delay| window on YouTube-authority negative-offset podcasts.
        var windowStart = episode.ReleaseUtc.AddDays(-YouTubeReleaseAuthoritySpotifyCatalogueDayTolerance);
        var windowEnd = expectedAudioRelease.Add(YouTubeReleaseAuthorityEnrichmentLookahead);
        var now = DateTime.UtcNow;
        return now >= windowStart && now <= windowEnd;
    }

    private static bool EpisodeMissingConfiguredPlatformIds(Episode episode, PodcastBase podcast)
    {
        var needsSpotify = !string.IsNullOrWhiteSpace(podcast.SpotifyId) &&
                           string.IsNullOrWhiteSpace(EpisodeServicePresence.SpotifyEpisodeId(episode));
        var needsApple = podcast.AppleId is > 0 && EpisodeServicePresence.AppleEpisodeId(episode) is null or 0;
        return needsSpotify || needsApple;
    }

    private static bool IsReleaseAuthorityAudioIdentityMissing(PodcastBase podcast, Episode episode) =>
        podcast.ReleaseAuthority switch
        {
            Service.Apple => EpisodeServicePresence.AppleEpisodeId(episode) is null or 0,
            Service.Spotify => string.IsNullOrWhiteSpace(EpisodeServicePresence.SpotifyEpisodeId(episode)) &&
                               !EpisodeServicePresence.HasUrl(episode, ServiceKeys.Spotify),
            _ => EpisodeMissingConfiguredPlatformIds(episode, podcast)
        };

    private static bool HasYouTubeIdentity(Episode episode) =>
        !string.IsNullOrWhiteSpace(EpisodeServicePresence.YouTubeEpisodeId(episode)) ||
        EpisodeServicePresence.HasUrl(episode, ServiceKeys.YouTube);

    private static bool HasSpotifyIdentity(Episode episode) =>
        !string.IsNullOrWhiteSpace(EpisodeServicePresence.SpotifyEpisodeId(episode)) ||
        EpisodeServicePresence.HasUrl(episode, ServiceKeys.Spotify);

    private static bool HasAudioPlatformConfigured(PodcastBase podcast) =>
        !string.IsNullOrWhiteSpace(podcast.SpotifyId) || podcast.AppleId != null;
}
