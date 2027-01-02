using System.Net;
using Microsoft.Extensions.Logging;
using RedditPodcastPoster.Episodes.Matching;
using RedditPodcastPoster.Models.Episodes;
using RedditPodcastPoster.Models.Podcasts;
using RedditPodcastPoster.PodcastServices.Abstractions.Models;
using RedditPodcastPoster.Text.Matchers;
using RedditPodcastPoster.UrlSubmission.Categorisation;

namespace RedditPodcastPoster.UrlSubmission.Matching;

public class EpisodeHelper(ILogger<EpisodeHelper> logger) : IEpisodeHelper
{
    /// <summary>Title-only bar: no release or duration evidence, so the title has to carry the match.</summary>
    private const int MinFuzzyTitleMatch = 95;

    /// <summary>
    /// Title bar for a YouTube↔audio pair that already agrees on release and duration. Same bar as
    /// <see cref="CrossPlatformMatchScorer"/> title credit (#1445).
    /// </summary>
    public const int MinCrossPlatformFuzzyTitleMatch = 70;

    /// <summary>
    /// Floor of the duration band for a YouTube↔audio pair. Tighter than the generic 5-minute
    /// cross-platform band because this path relaxes the title bar (#1445 review).
    /// </summary>
    public static readonly TimeSpan CrossPlatformDurationToleranceFloor = TimeSpan.FromMinutes(2);

    /// <summary>Proportional duration band for a YouTube↔audio pair, as a fraction of the longer length.</summary>
    public const double CrossPlatformDurationToleranceFraction = 0.03;

    /// <summary>
    /// Duration bound for a match made on secondary Spotify/Apple ids with no title evidence (#2337). A few seconds, so a
    /// same-day sibling of similar length is not joined (#1445).
    /// </summary>
    public static readonly TimeSpan SecondaryIdOnlyDurationTolerance = TimeSpan.FromSeconds(5);

    /// <summary>Greater of <see cref="CrossPlatformDurationToleranceFloor"/> and 3% of the longer length.</summary>
    public static TimeSpan CrossPlatformDurationTolerance(TimeSpan left, TimeSpan right)
    {
        var longer = left > right ? left : right;
        var proportional = TimeSpan.FromTicks((long)(longer.Ticks * CrossPlatformDurationToleranceFraction));
        return proportional > CrossPlatformDurationToleranceFloor ? proportional : CrossPlatformDurationToleranceFloor;
    }

    public bool IsMatchingEpisode(Episode episode, CategorisedItem categorisedItem)
    {
        var spotifyResolved = (categorisedItem.ResolvedSpotifyItem != null &&
                               !string.IsNullOrWhiteSpace(EpisodeServicePresence.SpotifyEpisodeId(episode)) &&
                               EpisodeServicePresence.SpotifyEpisodeId(episode) !=
                               categorisedItem.ResolvedSpotifyItem.EpisodeId) ||
                              categorisedItem.ResolvedSpotifyItem == null;
        var appleResolved = (categorisedItem.ResolvedAppleItem != null &&
                             EpisodeServicePresence.AppleEpisodeId(episode) != null &&
                             EpisodeServicePresence.AppleEpisodeId(episode) !=
                             categorisedItem.ResolvedAppleItem.EpisodeId) ||
                            categorisedItem.ResolvedAppleItem == null;
        var youTubeResolved = (categorisedItem.ResolvedYouTubeItem != null &&
                               !string.IsNullOrWhiteSpace(EpisodeServicePresence.YouTubeEpisodeId(episode)) &&
                               EpisodeServicePresence.YouTubeEpisodeId(episode) !=
                               categorisedItem.ResolvedYouTubeItem.EpisodeId) ||
                              categorisedItem.ResolvedYouTubeItem == null;
        var alreadyCategorised = spotifyResolved && appleResolved && youTubeResolved;
        var hasPodcastServiceItem =
            categorisedItem.ResolvedSpotifyItem != null ||
            categorisedItem.ResolvedAppleItem != null ||
            categorisedItem.ResolvedYouTubeItem != null;
        // A Sounds/IA/other submit has no Spotify/Apple/YouTube resolved item, so the
        // three-platform check is vacuously true. Only early-return when a podcast-service
        // item is present and already assigned to a different identity.
        if (hasPodcastServiceItem && alreadyCategorised)
        {
            return false;
        }

        var matchingSpotify = categorisedItem.ResolvedSpotifyItem != null &&
                              !string.IsNullOrWhiteSpace(EpisodeServicePresence.SpotifyEpisodeId(episode)) &&
                              EpisodeServicePresence.SpotifyEpisodeId(episode) ==
                              categorisedItem.ResolvedSpotifyItem.EpisodeId;
        var matchingApple = categorisedItem.ResolvedAppleItem != null &&
                            EpisodeServicePresence.AppleEpisodeId(episode) != null &&
                            EpisodeServicePresence.AppleEpisodeId(episode) ==
                            categorisedItem.ResolvedAppleItem.EpisodeId;
        var matchingYouTube = categorisedItem.ResolvedYouTubeItem != null &&
                              !string.IsNullOrWhiteSpace(EpisodeServicePresence.YouTubeEpisodeId(episode)) &&
                              EpisodeServicePresence.YouTubeEpisodeId(episode) ==
                              categorisedItem.ResolvedYouTubeItem.EpisodeId;
        var hasMatchingUrl = matchingSpotify || matchingApple || matchingYouTube;
        TryResolvedAuthority(categorisedItem, out var authority);
        if (hasMatchingUrl)
        {
            var matchesAuthorityIdentity = categorisedItem.Authority switch
            {
                Service.Spotify => matchingSpotify,
                Service.Apple => matchingApple,
                Service.YouTube => matchingYouTube,
                _ => false
            };

            // The submitted service's own id is definitive. An id that only came from a secondary
            // (MatchOtherServices) resolve can point at a different stored episode, so it must also
            // look like the submitted episode before it is accepted (#1445).
            if (matchesAuthorityIdentity || authority is null || authority.Service == Service.Other ||
                IsPlausiblySameEpisode(episode, authority))
            {
                return true;
            }

            // #1637: MatchOtherServices returned this episode's YouTube id for a Spotify/Apple submit.
            // Exact YouTube ownership on a YouTube-only episode plus release/duration agreement is
            // enough to enrich even when titles diverge (Spotify show-notes title vs YouTube live
            // title). Still reject conflicting part/episode markers so a same-day multi-part sibling
            // is not enriched when MatchOtherServices pointed at the wrong holder's YouTube id (#1445).
            // Without this path, CreateEpisode stamps the same YouTube id onto a new audio episode.
            if (matchingYouTube &&
                authority is not null &&
                IsYouTubeAudioPair(episode, authority.Service) &&
                !EpisodeTitlePartMarkers.Conflict(authority.Title, NormaliseTitle(episode.Title)) &&
                ReleaseAndDurationAgree(episode, authority, categorisedItem.MatchingPodcast))
            {
                return true;
            }

            // #2337: the mirror of #1637. A YouTube submit resolved the Spotify/Apple id of a stored audio episode
            // whose title differs (the upload was retitled).
            if ((matchingSpotify || matchingApple) &&
                authority is { Service: Service.YouTube } &&
                !HasDisagreeingAudioId(episode, categorisedItem) &&
                IsRetitledYouTubeUploadOfStoredAudio(episode, authority, categorisedItem.MatchingPodcast) &&
                !AnotherEpisodeAlsoFits(episode, authority, categorisedItem))
            {
                return true;
            }

            return false;
        }

        var nonPodcastUrlMatch =
            ClassifyResolvedNonPodcastUrl(episode, categorisedItem.ResolvedNonPodcastServiceItem);
        if (nonPodcastUrlMatch == true)
        {
            return true;
        }

        if (nonPodcastUrlMatch == false)
        {
            return false;
        }

        if (authority is null)
        {
            return false;
        }

        var episodeTitle = NormaliseTitle(episode.Title);
        var resolvedTitle = authority.Title;
        if (EpisodeTitlePartMarkers.Conflict(resolvedTitle, episodeTitle))
        {
            // pt.I vs pt.II (or ep 3 vs ep 4) are different episodes however close the stems are.
            return false;
        }

        if (string.Equals(resolvedTitle, episodeTitle, StringComparison.OrdinalIgnoreCase) ||
            resolvedTitle.Contains(episodeTitle) ||
            episodeTitle.Contains(resolvedTitle))
        {
            return true;
        }

        if (FuzzyMatcher.IsMatch(resolvedTitle, episodeTitle, e => e, MinFuzzyTitleMatch))
        {
            return true;
        }

        return IsCrossPlatformMatch(episode, authority, categorisedItem.MatchingPodcast) ||
               IsLateYouTubeUploadMatch(episode, authority, categorisedItem.MatchingPodcast) ||
               IsRepublishedAudioMatch(episode, authority, categorisedItem.MatchingPodcast);
    }

    public IReadOnlyList<string> ConflictingServiceKeys(Episode episode, CategorisedItem categorisedItem)
    {
        var authorityKey = categorisedItem.Authority switch
        {
            Service.Spotify => ServiceKeys.Spotify,
            Service.Apple => ServiceKeys.Apple,
            _ => null
        };
        if (authorityKey is null)
        {
            return [];
        }

        var conflicting = new List<string>();
        if (categorisedItem.ResolvedSpotifyItem is { } spotify &&
            EpisodeServicePresence.SpotifyEpisodeId(episode) is { } storedSpotifyId &&
            storedSpotifyId != spotify.EpisodeId)
        {
            conflicting.Add(ServiceKeys.Spotify);
        }

        if (categorisedItem.ResolvedAppleItem is { } apple &&
            EpisodeServicePresence.AppleEpisodeId(episode) is { } storedAppleId &&
            storedAppleId != apple.EpisodeId)
        {
            conflicting.Add(ServiceKeys.Apple);
        }

        if (!conflicting.Contains(authorityKey))
        {
            return [];
        }

        // The conflict is "would match but for the stored links": the same title, release and duration rules as
        // a normal submit decide, so a conflict prompt never fires for an episode a submit would not attach to.
        if (!TryResolvedAuthority(categorisedItem, out var authority) ||
            !IsMatchingEpisode(WithoutServiceLinks(episode, conflicting), categorisedItem))
        {
            return [];
        }

        // #1481: a title match alone is not enough. The stored episode already carries a different Spotify / Apple
        // identity, and an overwrite moves those links off it, so its release and length must also agree with the
        // submit (ConflictReleaseAndDurationAgree). A recurring title ("Bonus", "Trailer", "Part 1") on another
        // day, or a submit without a known length, is never a conflict.
        var check = ConflictReleaseAndDurationAgree(episode, authority!, categorisedItem.MatchingPodcast);
        if (!check.Agree)
        {
            logger.LogInformation(
                "Service-link conflict candidate '{EpisodeId}' matches the submitted title but is rejected: {Reason}. " +
                "Stored release {StoredRelease:O}, submitted release {SubmittedRelease:O}; stored length {StoredLength}, " +
                "submitted length {SubmittedLength}, length band {LengthBand} ({BandKind}).",
                episode.Id, check.Reason, episode.ReleaseUtc, authority!.Release, episode.Length, authority.Duration,
                check.LengthBand, check.StoredCarriesYouTube ? "YouTube-bearing: greater of 5 min or 12%" : "audio-only: greater of 2 min or 3%");
            return [];
        }

        return conflicting;
    }

    /// <summary>
    /// Detached copy of the fields <see cref="IsMatchingEpisode"/> reads, minus <paramref name="serviceKeys"/>'s
    /// ids and links. The stored episode is not changed.
    /// </summary>
    private static Episode WithoutServiceLinks(Episode episode, IReadOnlyCollection<string> serviceKeys)
    {
        var copy = new Episode
        {
            Id = episode.Id,
            PodcastId = episode.PodcastId,
            Title = episode.Title,
            Length = episode.Length,
            Ids = episode.Ids is { } ids
                ? new EpisodeIds { Spotify = ids.Spotify, Apple = ids.Apple, YouTube = ids.YouTube }
                : null,
            Services = episode.Services is { } services
                ? services
                    .Where(link => !serviceKeys.Contains(link.Key))
                    .ToDictionary(link => link.Key, link => link.Value, StringComparer.Ordinal)
                : null
        };
        copy.ReleaseUtc = episode.ReleaseUtc;
        if (serviceKeys.Contains(ServiceKeys.Spotify))
        {
            EpisodeServicePresence.SetSpotifyIdentity(copy, null);
        }

        if (serviceKeys.Contains(ServiceKeys.Apple))
        {
            EpisodeServicePresence.SetAppleIdentity(copy, null);
        }

        return copy;
    }

    /// <summary>
    /// YouTube↔audio pair (#1445): the stored episode carries the other platform's identity and is
    /// missing the submitted one, releases share a calendar day (or sit within the same-release
    /// window, or line up with the podcast's YouTube publishing delay), durations are within the
    /// cross-platform band (<see cref="CrossPlatformDurationTolerance"/>), the titles carry no conflicting
    /// part or episode number, and they clear <see cref="MinCrossPlatformFuzzyTitleMatch"/>.
    /// </summary>
    private static bool IsCrossPlatformMatch(Episode episode, ResolvedAuthority authority, Podcast? podcast)
    {
        if (!IsYouTubeAudioPair(episode, authority.Service))
        {
            return false;
        }

        return !EpisodeTitlePartMarkers.Conflict(authority.Title, NormaliseTitle(episode.Title)) &&
               ReleaseAndDurationAgree(episode, authority, podcast) &&
               FuzzyMatcher.Score(authority.Title, NormaliseTitle(episode.Title)) >=
               MinCrossPlatformFuzzyTitleMatch;
    }

    /// <summary>
    /// #1806: a submitted YouTube video uploaded long after the stored audio episode (no YouTube on it). The release
    /// windows of <see cref="IsCrossPlatformMatch"/> cannot hold, so the shared <c>Episode N</c> marker, the same title
    /// stem and a duration in the YouTube-audio band decide (<see cref="LateYouTubeUploadMatch"/>, the indexer's rule).
    /// A submitted URL is explicit curator intent, but the same evidence is still required: only a YouTube authority
    /// qualifies, a podcast episode-match regex that says the numbers differ wins, and a stored episode that already
    /// holds YouTube is never a candidate (<see cref="IsYouTubeAudioPair"/>).
    /// </summary>
    private static bool IsLateYouTubeUploadMatch(Episode episode, ResolvedAuthority authority, Podcast? podcast)
    {
        if (authority.Service != Service.YouTube || !IsYouTubeAudioPair(episode, authority.Service))
        {
            return false;
        }

        var episodeTitle = NormaliseTitle(episode.Title);
        var regex = EpisodeMatchRegexes.TryCreate(podcast?.EpisodeMatchRegex);
        if (EpisodeNumbers.Compare(authority.Title, episodeTitle, regex) == EpisodeNumberVerdict.Different)
        {
            return false;
        }

        return LateYouTubeUploadMatch.IsSameEpisode(
            episodeTitle, episode.Length, authority.Title, authority.Duration, podcast?.Name);
    }

    /// <summary>
    /// #1888: a submitted Spotify or Apple item published long after the stored YouTube-only episode of the same
    /// recording. The reverse of <see cref="IsLateYouTubeUploadMatch"/>; the release windows cannot hold, so an equal
    /// title stem (leading ordinal and case ignored) and a tight duration decide (<see cref="RepublishedAudioMatch"/>;
    /// the indexer uses the same definition, #1889). Only an audio authority against a stored
    /// episode that holds YouTube and lacks that platform qualifies (<see cref="IsYouTubeAudioPair"/>), and a podcast
    /// episode-match regex that says the numbers differ wins, as in <see cref="IsLateYouTubeUploadMatch"/>.
    /// </summary>
    private static bool IsRepublishedAudioMatch(Episode episode, ResolvedAuthority authority, Podcast? podcast)
    {
        if (authority.Service is not (Service.Spotify or Service.Apple) ||
            !IsYouTubeAudioPair(episode, authority.Service))
        {
            return false;
        }

        var episodeTitle = NormaliseTitle(episode.Title);
        var regex = EpisodeMatchRegexes.TryCreate(podcast?.EpisodeMatchRegex);
        if (EpisodeNumbers.Compare(authority.Title, episodeTitle, regex) == EpisodeNumberVerdict.Different)
        {
            return false;
        }

        return RepublishedAudioMatch.IsSameEpisode(
            episodeTitle, episode.Length, authority.Title, authority.Duration, podcast?.Name);
    }

    /// <summary>
    /// #2337: a YouTube submit against stored audio without YouTube, reached only through a matching Spotify or Apple
    /// id. There is no title evidence, so release and duration must agree, the lengths must be within
    /// <see cref="SecondaryIdOnlyDurationTolerance"/>, and neither part nor episode numbers may conflict.
    /// </summary>
    private static bool IsRetitledYouTubeUploadOfStoredAudio(Episode episode, ResolvedAuthority authority,
        Podcast? podcast)
    {
        var episodeTitle = NormaliseTitle(episode.Title);
        var regex = EpisodeMatchRegexes.TryCreate(podcast?.EpisodeMatchRegex);
        return IsYouTubeAudioPair(episode, authority.Service) &&
               !EpisodeTitlePartMarkers.Conflict(authority.Title, episodeTitle) &&
               EpisodeNumbers.Compare(authority.Title, episodeTitle, regex) != EpisodeNumberVerdict.Different &&
               ReleaseAndDurationAgree(episode, authority, podcast) &&
               (authority.Duration - episode.Length).Duration() <= SecondaryIdOnlyDurationTolerance;
    }

    /// <summary>
    /// The resolved Spotify or Apple id differs from the one stored on the episode. The two lookups then disagree, so
    /// at least one picked another recording (#2337).
    /// </summary>
    private static bool HasDisagreeingAudioId(Episode episode, CategorisedItem categorisedItem) =>
        (categorisedItem.ResolvedSpotifyItem is { } spotify &&
         EpisodeServicePresence.SpotifyEpisodeId(episode) is { Length: > 0 } storedSpotifyId &&
         storedSpotifyId != spotify.EpisodeId) ||
        (categorisedItem.ResolvedAppleItem is { } apple &&
         EpisodeServicePresence.AppleEpisodeId(episode) is { } storedAppleId &&
         storedAppleId != apple.EpisodeId);

    /// <summary>
    /// Another stored episode of the podcast also passes the release and length rule, so neither it nor the id hit
    /// says which recording this is (#2337).
    /// </summary>
    private static bool AnotherEpisodeAlsoFits(Episode episode, ResolvedAuthority authority,
        CategorisedItem categorisedItem) =>
        categorisedItem.MatchingPodcastEpisodes?.Any(other =>
            other.Id != episode.Id &&
            ReleaseAndDurationAgree(other, authority, categorisedItem.MatchingPodcast) &&
            (authority.Duration - other.Length).Duration() <= SecondaryIdOnlyDurationTolerance) == true;

    /// <summary>
    /// A secondary-id hit needs title evidence: equal, contained, or fuzzy at the cross-platform bar,
    /// with no conflicting part or episode number. Release and duration alone are not enough, because a
    /// same-day sibling (the other part, or a similar-length daily episode) would pass (#1445 review).
    /// </summary>
    private static bool IsPlausiblySameEpisode(Episode episode, ResolvedAuthority authority)
    {
        var episodeTitle = NormaliseTitle(episode.Title);
        if (EpisodeTitlePartMarkers.Conflict(authority.Title, episodeTitle))
        {
            return false;
        }

        return string.Equals(authority.Title, episodeTitle, StringComparison.OrdinalIgnoreCase) ||
               authority.Title.Contains(episodeTitle) ||
               episodeTitle.Contains(authority.Title) ||
               FuzzyMatcher.Score(authority.Title, episodeTitle) >= MinCrossPlatformFuzzyTitleMatch;
    }

    private readonly record struct ConflictEvidence(
        bool Agree, string Reason, TimeSpan LengthBand, bool StoredCarriesYouTube);

    /// <summary>
    /// #1481 release and length gate for a service-link conflict. The rule follows what the stored episode carries:
    /// <list type="bullet">
    /// <item>Stored episode carries YouTube: its release and length may be the YouTube ones, so the #1445 / #1472
    /// YouTube↔audio rules apply. Release in the same-release window, on the same calendar day, or aligned with the
    /// podcast's YouTube publishing delay; length within the title-supported band
    /// (<see cref="EpisodeDurationTolerance.TitleSupportedYouTubeAudio"/>: greater of 5 min or 12%, for an
    /// ad-stripped YouTube cut). The title has already matched.</item>
    /// <item>Audio-only stored episode (audio vs audio): release in the same-release window or on the same calendar
    /// day (Spotify releases are date-only), never by delay alignment; length within
    /// <see cref="CrossPlatformDurationTolerance"/> (greater of 2 min or 3%).</item>
    /// </list>
    /// </summary>
    private static ConflictEvidence ConflictReleaseAndDurationAgree(Episode episode, ResolvedAuthority authority,
        Podcast? podcast)
    {
        var storedCarriesYouTube = !string.IsNullOrWhiteSpace(EpisodeServicePresence.YouTubeEpisodeId(episode)) ||
                                   EpisodeServicePresence.HasUrl(episode, ServiceKeys.YouTube);
        var band = storedCarriesYouTube
            ? EpisodeDurationTolerance.TitleSupportedYouTubeAudio(authority.Duration, episode.Length)
            : CrossPlatformDurationTolerance(authority.Duration, episode.Length);
        if (authority.Duration <= TimeSpan.Zero || episode.Length <= TimeSpan.Zero)
        {
            return new ConflictEvidence(false, "a length is unknown", band, storedCarriesYouTube);
        }

        if ((authority.Duration - episode.Length).Duration() > band)
        {
            return new ConflictEvidence(false, "the lengths differ by more than the band", band, storedCarriesYouTube);
        }

        var releaseAgrees =
            (authority.Release - episode.ReleaseUtc).Duration() < EpisodeReleaseTolerance.SameReleaseThreshold ||
            DateOnly.FromDateTime(authority.Release) == DateOnly.FromDateTime(episode.ReleaseUtc) ||
            (storedCarriesYouTube && podcast != null &&
             EpisodeReleaseTolerance.IsYouTubePublishDelayAligned(
                 authority.Release, episode.ReleaseUtc, podcast.YouTubePublishingDelay()));
        return releaseAgrees
            ? new ConflictEvidence(true, string.Empty, band, storedCarriesYouTube)
            : new ConflictEvidence(false,
                storedCarriesYouTube
                    ? "the release is not in the same-release window, on the same day or aligned with the YouTube publishing delay"
                    : "the release is not in the same-release window or on the same day (audio-only: no delay alignment)",
                band, storedCarriesYouTube);
    }

    private static bool ReleaseAndDurationAgree(Episode episode, ResolvedAuthority authority, Podcast? podcast)
    {
        if (authority.Duration <= TimeSpan.Zero || episode.Length <= TimeSpan.Zero)
        {
            return false;
        }

        var durationDelta = (authority.Duration - episode.Length).Duration();
        if (durationDelta > CrossPlatformDurationTolerance(authority.Duration, episode.Length))
        {
            return false;
        }

        var releaseDelta = (authority.Release - episode.ReleaseUtc).Duration();
        if (releaseDelta < EpisodeReleaseTolerance.SameReleaseThreshold)
        {
            return true;
        }

        var (audioRelease, youTubeRelease) = authority.Service == Service.YouTube
            ? (episode.ReleaseUtc, authority.Release)
            : (authority.Release, episode.ReleaseUtc);
        if (EpisodeReleaseTolerance.AreCrossPlatformReleasesOnSameCalendarDay(audioRelease, youTubeRelease))
        {
            return true;
        }

        return podcast != null &&
               EpisodeReleaseTolerance.IsYouTubePublishDelayAligned(
                   audioRelease,
                   youTubeRelease,
                   podcast.YouTubePublishingDelay());
    }

    private static bool IsYouTubeAudioPair(Episode episode, Service authorityService)
    {
        var hasYouTube = !string.IsNullOrWhiteSpace(EpisodeServicePresence.YouTubeEpisodeId(episode)) ||
                         EpisodeServicePresence.HasUrl(episode, ServiceKeys.YouTube);
        var hasSpotify = !string.IsNullOrWhiteSpace(EpisodeServicePresence.SpotifyEpisodeId(episode)) ||
                         EpisodeServicePresence.HasUrl(episode, ServiceKeys.Spotify);
        var hasApple = EpisodeServicePresence.AppleEpisodeId(episode) is not null and not 0 ||
                       EpisodeServicePresence.HasUrl(episode, ServiceKeys.Apple);
        return authorityService switch
        {
            Service.Spotify => hasYouTube && !hasSpotify,
            Service.Apple => hasYouTube && !hasApple,
            Service.YouTube => !hasYouTube && (hasSpotify || hasApple),
            _ => false
        };
    }

    private sealed record ResolvedAuthority(Service Service, string Title, DateTime Release, TimeSpan Duration);

    private static bool TryResolvedAuthority(CategorisedItem categorisedItem, out ResolvedAuthority? authority)
    {
        authority = categorisedItem switch
        {
            { Authority: Service.Apple, ResolvedAppleItem: { } apple } =>
                Create(Service.Apple, apple.EpisodeTitle, apple.Release, apple.Duration),
            { Authority: Service.Spotify, ResolvedSpotifyItem: { } spotify } =>
                Create(Service.Spotify, spotify.EpisodeTitle, spotify.Release, spotify.Duration),
            { Authority: Service.YouTube, ResolvedYouTubeItem: { } youTube } =>
                Create(Service.YouTube, youTube.EpisodeTitle, youTube.Release, youTube.Duration),
            { Authority: Service.Other } =>
                Create(Service.Other, categorisedItem.ResolvedNonPodcastServiceItem?.Title, default, TimeSpan.Zero),
            _ => null
        };
        return authority != null;

        static ResolvedAuthority? Create(Service service, string? title, DateTime release, TimeSpan duration) =>
            string.IsNullOrWhiteSpace(title)
                ? null
                : new ResolvedAuthority(service, NormaliseTitle(title), release, duration);
    }

    private static string NormaliseTitle(string title) => WebUtility.HtmlDecode(title.Trim());

    /// <summary>
    /// <see langword="true"/> same streaming-service URL; <see langword="false"/> same key,
    /// different URL (conflict — do not title-match); <see langword="null"/> no keyed URL to compare.
    /// </summary>
    private static bool? ClassifyResolvedNonPodcastUrl(Episode episode, ResolvedNonPodcastServiceItem? item)
    {
        if (item?.Url is null || item.StreamingService is not { } service)
        {
            return null;
        }

        var existing = EpisodeServicePresence.TryGetUrl(episode, service);
        if (existing is null)
        {
            return null;
        }

        return Uri.Compare(
                   existing,
                   item.Url,
                   UriComponents.Scheme | UriComponents.Host | UriComponents.Path,
                   UriFormat.Unescaped,
                   StringComparison.OrdinalIgnoreCase) == 0;
    }
}
