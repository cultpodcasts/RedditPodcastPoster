using Microsoft.Extensions.Logging;
using DomainPodcast = RedditPodcastPoster.Models.Podcasts.Podcast;
using Api.Models;
using Api.Services.Catalogue;
using Api.Services.Episodes;
using RedditPodcastPoster.PodcastServices.YouTube.Playlist;
using RedditPodcastPoster.Models.Social;
using RedditPodcastPoster.Text.HashTags;

namespace Api.Services.Podcasts;

public class PodcastChangeApplier(ILogger<PodcastChangeApplier> logger)
{
    public void Apply(DomainPodcast podcast, PodcastChangeRequest podcastChangeRequest)
    {
        if (podcastChangeRequest.Removed != null)
        {
            podcast.Removed = podcastChangeRequest.Removed;
        }

        if (podcastChangeRequest.SearchTerms != null)
        {
            podcast.SearchTerms = PlayableChangeApplier.NormaliseSearchTerms(podcastChangeRequest.SearchTerms);
        }

        if (podcastChangeRequest.IndexAllEpisodes != null)
        {
            podcast.IndexAllEpisodes = podcastChangeRequest.IndexAllEpisodes.Value;
            // Index-all and include-title regex are mutually exclusive: with IndexAllEpisodes
            // true the include filter is skipped, so clear a leftover pattern when opting in.
            if (podcastChangeRequest.IndexAllEpisodes.Value)
            {
                podcast.EpisodeIncludeTitleRegex = string.Empty;
            }
        }

        if (podcastChangeRequest.BypassShortEpisodeChecking != null)
        {
            podcast.BypassShortEpisodeChecking = podcastChangeRequest.BypassShortEpisodeChecking.Value;
        }

        if (podcastChangeRequest.AlwaysPromoteAsHero != null)
        {
            podcast.AlwaysPromoteAsHero = podcastChangeRequest.AlwaysPromoteAsHero.Value;
        }

        if (podcastChangeRequest.CarriesFilms != null)
        {
            podcast.CarriesFilms = podcastChangeRequest.CarriesFilms.Value ? true : null;
        }

        if (podcastChangeRequest.DeclinedFilmIds != null)
        {
            var declined = podcastChangeRequest.DeclinedFilmIds.Distinct().ToList();
            podcast.DeclinedFilmIds = declined.Count == 0 ? null : declined;
        }

        if (podcastChangeRequest.IndexRemoved != null)
        {
            podcast.IndexRemoved = podcastChangeRequest.IndexRemoved.Value ? true : null;
        }

        if (podcastChangeRequest.MinimumDuration != null)
        {
            if (string.IsNullOrWhiteSpace(podcastChangeRequest.MinimumDuration))
            {
                podcast.MinimumDuration = null;
            }
            else
            {
                podcast.MinimumDuration = TimeSpan.TryParse(podcastChangeRequest.MinimumDuration, out var duration)
                    ? duration
                    : null;
                if (podcast.MinimumDuration == null)
                {
                    logger.LogWarning("Invalid minimum-duration format; '{minimumDuration}'.",
                        podcastChangeRequest.MinimumDuration);
                }
            }
        }

        if (podcastChangeRequest.ReleaseAuthority != null)
        {
            podcast.ReleaseAuthority = podcastChangeRequest.ReleaseAuthority.Value;
        }

        if (podcastChangeRequest.UnsetReleaseAuthority != null && podcastChangeRequest.UnsetReleaseAuthority.Value)
        {
            podcast.ReleaseAuthority = null;
        }

        if (podcastChangeRequest.PrimaryPostService != null)
        {
            podcast.PrimaryPostService = podcastChangeRequest.PrimaryPostService.Value;
        }

        if (podcastChangeRequest.UnsetPrimaryPostService != null && podcastChangeRequest.UnsetPrimaryPostService.Value)
        {
            podcast.PrimaryPostService = null;
        }

        if (podcastChangeRequest.SpotifyId != null)
        {
            podcast.SpotifyId = podcastChangeRequest.SpotifyId == string.Empty
                ? string.Empty
                : podcastChangeRequest.SpotifyId;
        }

        if (podcastChangeRequest.AppleId != null ||
            (podcastChangeRequest.NullAppleId.HasValue && podcastChangeRequest.NullAppleId.Value))
        {
            if (podcastChangeRequest.NullAppleId.HasValue && podcastChangeRequest.NullAppleId.Value)
            {
                podcast.AppleId = null;
            }
            else if (podcastChangeRequest.AppleId.HasValue)
            {
                podcast.AppleId = podcastChangeRequest.AppleId.Value;
            }
            else
            {
                throw new InvalidOperationException("Indeterminate state of apple-id");
            }
        }

        if (podcastChangeRequest.BbcSoundsBrandPid != null)
        {
            podcast.BbcSoundsBrandPid = string.IsNullOrWhiteSpace(podcastChangeRequest.BbcSoundsBrandPid)
                ? null
                : podcastChangeRequest.BbcSoundsBrandPid.Trim();
        }

        if (podcastChangeRequest.YouTubePublishingDelayTimeSpan != null)
        {
            if (podcastChangeRequest.YouTubePublishingDelayTimeSpan == string.Empty)
            {
                podcast.YouTubePublicationOffset = null;
            }
            else
            {
                podcast.YouTubePublicationOffset =
                    TimeSpan.Parse(podcastChangeRequest.YouTubePublishingDelayTimeSpan).Ticks;
            }
        }

        if (podcastChangeRequest.YouTubeChannelId != null)
        {
            // Trimmed; whitespace / "" clears to empty (Podcast stores empty, not null).
            podcast.YouTubeChannelId = string.IsNullOrWhiteSpace(podcastChangeRequest.YouTubeChannelId)
                ? string.Empty
                : podcastChangeRequest.YouTubeChannelId.Trim();
        }

        if (podcastChangeRequest.YouTubePlaylistId != null)
        {
            YouTubePlaylistIdChange.Apply(podcast, podcastChangeRequest.YouTubePlaylistId, logger);
        }

        PodcastAdditionalYouTubeChannels.Apply(podcast, podcastChangeRequest);

        if (podcastChangeRequest.ClearYouTubeIndexingHints == true)
        {
            podcast.YouTubeIndexingHints = null;
        }

        if (podcastChangeRequest.SkipEnrichingFromYouTube != null)
        {
            podcast.SkipEnrichingFromYouTube = podcastChangeRequest.SkipEnrichingFromYouTube.Value;
        }

        if (podcastChangeRequest.TwitterHandle != null)
        {
            podcast.TwitterHandle = SocialHandle.Normalise(podcastChangeRequest.TwitterHandle, SocialNetwork.Twitter) ?? string.Empty;
        }

        if (podcastChangeRequest.BlueskyHandle != null)
        {
            var bluesky = SocialHandle.Normalise(podcastChangeRequest.BlueskyHandle, SocialNetwork.Bluesky);
            podcast.BlueskyHandle = string.IsNullOrEmpty(bluesky) ? null : bluesky;
        }

        if (podcastChangeRequest.EnrichmentHashTags != null)
        {
            podcast.EnrichmentHashTags = !podcastChangeRequest.EnrichmentHashTags.Any()
                ? null
                : HashtagText.FilterPermittedEnrichmentHashTags(podcastChangeRequest.EnrichmentHashTags);
        }

        if (podcastChangeRequest.HashTag != null)
        {
            podcast.HashTag = podcastChangeRequest.HashTag == string.Empty
                ? null
                : HashtagText.FilterPermittedStoredHashTagField(podcastChangeRequest.HashTag);
        }

        if (podcastChangeRequest.TitleRegex != null)
        {
            podcast.TitleRegex = podcastChangeRequest.TitleRegex;
        }

        if (podcastChangeRequest.DescriptionRegex != null)
        {
            podcast.DescriptionRegex = podcastChangeRequest.DescriptionRegex;
        }

        if (podcastChangeRequest.EpisodeMatchRegex != null)
        {
            podcast.EpisodeMatchRegex = podcastChangeRequest.EpisodeMatchRegex;
        }

        if (podcastChangeRequest.EpisodeIncludeTitleRegex != null)
        {
            podcast.EpisodeIncludeTitleRegex = podcastChangeRequest.EpisodeIncludeTitleRegex;
            // Non-empty include-title regex is an alternate auto-index path and must not
            // leave IndexAllEpisodes true (filter only runs when IndexAllEpisodes is false).
            // Clearing to whitespace/empty must not force the flag off.
            if (!string.IsNullOrWhiteSpace(podcastChangeRequest.EpisodeIncludeTitleRegex))
            {
                podcast.IndexAllEpisodes = false;
            }
        }

        if (podcastChangeRequest.DefaultSubject != null)
        {
            podcast.DefaultSubject = podcastChangeRequest.DefaultSubject == string.Empty
                ? null
                : podcastChangeRequest.DefaultSubject;
        }

        if (podcastChangeRequest.IgnoreAllEpisodes != null)
        {
            if (podcastChangeRequest.IgnoreAllEpisodes.HasValue && podcastChangeRequest.IgnoreAllEpisodes.Value)
            {
                podcast.IgnoreAllEpisodes = true;
            }
            else
            {
                podcast.IgnoreAllEpisodes = null;
            }
        }

        if (podcastChangeRequest.IgnoredSubjects != null)
        {
            podcast.IgnoredSubjects = podcastChangeRequest.IgnoredSubjects;
        }

        if (podcastChangeRequest.IgnoredAssociatedSubjects != null)
        {
            podcast.IgnoredAssociatedSubjects = podcastChangeRequest.IgnoredAssociatedSubjects;
        }

        if (podcastChangeRequest.Language != null)
        {
            podcast.Language = EpisodeChangeApplier.NormaliseEpisodeLanguage(podcastChangeRequest.Language);
        }

        if (podcastChangeRequest.KnownTerms != null)
        {
            podcast.KnownTerms = podcastChangeRequest.KnownTerms.Length > 0 ? podcastChangeRequest.KnownTerms : null;
        }
    }
}
