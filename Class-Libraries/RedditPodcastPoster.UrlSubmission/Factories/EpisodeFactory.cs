using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using RedditPodcastPoster.Configuration;
using RedditPodcastPoster.Models.Catalogue;
using RedditPodcastPoster.Models.Episodes;
using RedditPodcastPoster.Models.Podcasts;
using RedditPodcastPoster.UrlSubmission.Categorisation;
using RedditPodcastPoster.UrlSubmission.Enrichers;
using RedditPodcastPoster.Configuration.Options;
using RedditPodcastPoster.PodcastServices.Abstractions.Streaming;

namespace RedditPodcastPoster.UrlSubmission.Factories;

public class EpisodeFactory(
    IDescriptionHelper descriptionHelper,
    IOptions<PostingCriteria> postingCriteria,
    ILogger<EpisodeFactory> logger
) : IEpisodeFactory
{
    private readonly PostingCriteria _postingCriteria = postingCriteria.Value;

    public Episode CreateEpisode(CategorisedItem categorisedItem)
    {
        string title;
        DateTime release;
        TimeSpan length;
        bool @explicit;
        string description;

        switch (categorisedItem.Authority)
        {
            case Service.Apple:
                title = categorisedItem.ResolvedAppleItem!.EpisodeTitle;
                release = categorisedItem.ResolvedAppleItem.Release;
                length = categorisedItem.ResolvedAppleItem.Duration;
                @explicit = categorisedItem.ResolvedAppleItem.Explicit;
                description = categorisedItem.ResolvedAppleItem.EpisodeDescription;
                break;
            case Service.Spotify:
                title = categorisedItem.ResolvedSpotifyItem!.EpisodeTitle;
                release =
                    categorisedItem.ResolvedSpotifyItem.Release.TimeOfDay == TimeSpan.Zero &&
                    categorisedItem.ResolvedAppleItem != null
                        ? categorisedItem.ResolvedAppleItem.Release
                        : categorisedItem.ResolvedSpotifyItem.Release;
                length = categorisedItem.ResolvedSpotifyItem.Duration;
                @explicit = categorisedItem.ResolvedSpotifyItem.Explicit;
                description = categorisedItem.ResolvedSpotifyItem.EpisodeDescription;
                break;
            case Service.YouTube:
                title = categorisedItem.ResolvedYouTubeItem!.EpisodeTitle;
                release = categorisedItem.ResolvedYouTubeItem.Release;
                length = categorisedItem.ResolvedYouTubeItem.Duration;
                @explicit = categorisedItem.ResolvedYouTubeItem.Explicit;
                description = categorisedItem.ResolvedYouTubeItem.EpisodeDescription;
                break;
            case Service.Other:
                title = categorisedItem.ResolvedNonPodcastServiceItem!.Title!;
                release = categorisedItem.ResolvedNonPodcastServiceItem.Release ?? DateTime.MinValue;
                length = categorisedItem.ResolvedNonPodcastServiceItem.Duration ?? TimeSpan.Zero;
                @explicit = categorisedItem.ResolvedNonPodcastServiceItem.Explicit;
                description = categorisedItem.ResolvedNonPodcastServiceItem.Description ?? string.Empty;
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(categorisedItem.Authority));
        }

        if (string.IsNullOrWhiteSpace(description))
        {
            description = descriptionHelper.EnrichMissingDescription(categorisedItem);
        }

        var newEpisode = new Episode
        {
            Id = Guid.NewGuid(),
            Title = title,
            ReleaseUtc = release,
            Length = length,
            Explicit = @explicit,
            Description = description
        };
        CatalogueCreated.Stamp(newEpisode);
        if (categorisedItem.ResolvedSpotifyItem != null)
        {
            EpisodeServicePresence.SetSpotifyIdentity(newEpisode, categorisedItem.ResolvedSpotifyItem.EpisodeId);
            EpisodeServicePresence.Upsert(
                newEpisode,
                ServiceKeys.Spotify,
                categorisedItem.ResolvedSpotifyItem.Url,
                categorisedItem.ResolvedSpotifyItem.Image);
        }

        if (categorisedItem.ResolvedAppleItem != null)
        {
            EpisodeServicePresence.SetAppleIdentity(newEpisode, categorisedItem.ResolvedAppleItem.EpisodeId);
            EpisodeServicePresence.Upsert(
                newEpisode,
                ServiceKeys.Apple,
                categorisedItem.ResolvedAppleItem.Url,
                categorisedItem.ResolvedAppleItem.Image);
        }

        if (categorisedItem.ResolvedYouTubeItem != null)
        {
            var youTubeId = categorisedItem.ResolvedYouTubeItem.EpisodeId;
            // #1637: never stamp a YouTube id another episode on this podcast already holds.
            // Match should have enriched that holder; if it did not, create Spotify/Apple-only.
            var heldBySibling = categorisedItem.MatchingPodcastEpisodes?.Any(existing =>
                string.Equals(
                    EpisodeServicePresence.YouTubeEpisodeId(existing),
                    youTubeId,
                    StringComparison.Ordinal)) == true;
            if (heldBySibling)
            {
                logger.LogWarning(
                    "Skipping YouTube id '{YouTubeId}' on new episode '{EpisodeTitle}': another episode on podcast '{PodcastName}' already holds it.",
                    youTubeId, title, categorisedItem.MatchingPodcast?.Name ?? "(none)");
            }
            else
            {
                EpisodeServicePresence.SetYouTubeIdentity(newEpisode, youTubeId);
                EpisodeServicePresence.Upsert(
                    newEpisode,
                    ServiceKeys.YouTube,
                    categorisedItem.ResolvedYouTubeItem.Url,
                    categorisedItem.ResolvedYouTubeItem.Image);
            }
        }

        if (categorisedItem.ResolvedNonPodcastServiceItem?.Url is { } nonPodcastUrl)
        {
            var catalogKey = StreamingServiceCatalog.TryResolveKey(nonPodcastUrl)
                             ?? ServiceCatalog.KeyFromUnknownHost(nonPodcastUrl);
            if (catalogKey != null)
            {
                EpisodeServicePresence.Upsert(
                    newEpisode,
                    catalogKey,
                    StreamingServiceCatalog.CanonicalUrlOrSelf(catalogKey, nonPodcastUrl),
                    categorisedItem.ResolvedNonPodcastServiceItem.Image);
            }
        }
        if (categorisedItem.MatchingPodcast != null)
        {
            if (categorisedItem.MatchingPodcast.HasIgnoreAllEpisodes())
            {
                newEpisode.Ignored = true;
            }
            else if (categorisedItem.MatchingPodcast.BypassShortEpisodeChecking.HasValue &&
                     categorisedItem.MatchingPodcast.BypassShortEpisodeChecking.Value)
            {
                newEpisode.Ignored = false;
            }
            else
            {
                newEpisode.Ignored = IsShorterThanPostingMinimum(categorisedItem, length);
            }
        }
        else
        {
            newEpisode.Ignored = IsShorterThanPostingMinimum(categorisedItem, length);
        }

        if (categorisedItem.MatchingPodcast != null && categorisedItem.MatchingPodcast.HasIgnoreAllEpisodes())
        {
            newEpisode.Ignored = true;
        }

        logger.LogInformation(
            "Created episode with spotify-id '{EpisodeId}', apple-id '{L}', youtube-id '{S}' and episode-id '{NewEpisodeId}'.",
            categorisedItem.ResolvedSpotifyItem?.EpisodeId, categorisedItem.ResolvedAppleItem?.EpisodeId,
            categorisedItem.ResolvedYouTubeItem?.EpisodeId, newEpisode.Id);
        return newEpisode;
    }

    private bool IsShorterThanPostingMinimum(CategorisedItem categorisedItem, TimeSpan length)
    {
        if (categorisedItem.Authority == Service.Other &&
            categorisedItem.ResolvedNonPodcastServiceItem?.Duration is null)
        {
            return false;
        }

        var minimum = categorisedItem.MatchingPodcast?.MinimumDuration ?? _postingCriteria.MinimumDuration;
        return length < minimum;
    }
}