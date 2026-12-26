using Microsoft.Extensions.Logging;
using RedditPodcastPoster.EpisodeLookup;
using RedditPodcastPoster.Episodes.Adapters;
using RedditPodcastPoster.Episodes.Adapters.Inputs;
using RedditPodcastPoster.Episodes.Applying;
using RedditPodcastPoster.Episodes.Matching;
using RedditPodcastPoster.Models.Episodes;
using RedditPodcastPoster.Models.Podcasts;
using RedditPodcastPoster.PodcastServices.Abstractions;
using RedditPodcastPoster.PodcastServices.Abstractions.Enriching;
using RedditPodcastPoster.PodcastServices.Spotify.Extensions;
using RedditPodcastPoster.PodcastServices.Spotify.Factories;
using RedditPodcastPoster.PodcastServices.Spotify.Logging;
using RedditPodcastPoster.PodcastServices.Spotify.Mapping;
using RedditPodcastPoster.PodcastServices.Spotify.Resolvers;
using RedditPodcastPoster.Text;
using RedditPodcastPoster.PodcastServices.Abstractions.Models;
using RedditPodcastPoster.Text.Sanitisers;
using SpotifyAPI.Web;

namespace RedditPodcastPoster.PodcastServices.Spotify.Enrichers;

public class SpotifyEpisodeEnricher(
    ISpotifyEpisodeResolver spotifyEpisodeResolver,
    IEpisodePlatformMatcher platformMatcher,
    IEpisodeCatalogueAdapter<SpotifyCatalogueInput> spotifyAdapter,
    IPlatformEnrichmentApplicator enrichmentApplicator,
    ISpotifyEnrichmentSideEffect enrichmentSideEffect,
    IHtmlSanitiser htmlSanitiser,
    ICatalogueLookupMisses lookupMisses,
    ILogger<SpotifyEpisodeEnricher> logger)
    : PlatformEpisodeEnricherTemplate(enrichmentApplicator), ISpotifyEpisodeEnricher
{
    public async Task Enrich(
        EnrichmentRequest request,
        IndexingContext indexingContext,
        EnrichmentContext enrichmentContext)
    {
        var findSpotifyEpisodeRequest = FindSpotifyEpisodeRequestFactory.Create(
            request.Podcast,
            request.Episode,
            lookupMisses.GetKnown(request.Podcast.Id));
        var expectedRelease = findSpotifyEpisodeRequest.Released ?? request.Episode.ReleaseUtc;
        var probeEpisode = new Episode
        {
            Title = request.Episode.Title,
            Length = request.Episode.Length,
            ReleaseUtc = expectedRelease
        };
        var assignedSpotifyIds = request.Episodes
            .Select(EpisodeServicePresence.SpotifyEpisodeId)
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .Select(id => id!)
            .ToHashSet(StringComparer.Ordinal);

        // #2141: audio a usual release interval after a video-only episode belongs to a later release.
        var usualIntervalDays = UsualReleaseInterval.Days(request.Episodes);
        var refusedSpotifyIds = new HashSet<string>(StringComparer.Ordinal);

        var findEpisodeResult = await spotifyEpisodeResolver.FindEpisode(
            findSpotifyEpisodeRequest,
            indexingContext,
            y => !assignedSpotifyIds.Contains(y.Id) &&
                 findSpotifyEpisodeRequest.Released.HasValue &&
                 platformMatcher.CatalogueReleaseMatches(
                     probeEpisode,
                     CreateSpotifyCandidate(y),
                     request.Podcast) &&
                 !IsLaterReleases(y));

        if (refusedSpotifyIds.Count > 0)
        {
            logger.LogWarning(
                "Spotify enrich refused a later release's audio: episode-id='{EpisodeId}' podcast-id='{PodcastId}' spotify-ids='{SpotifyIds}' usual-interval-days='{IntervalDays}'.",
                request.Episode.Id,
                request.Podcast.Id,
                string.Join(",", refusedSpotifyIds),
                usualIntervalDays);
        }

        if (findEpisodeResult.FullEpisode != null &&
            !findEpisodeResult.FullEpisode.IsSpotifyFree() &&
            !SpotifyNonPlayableSkipLogger.IsMarketUnavailable(
                findEpisodeResult.FullEpisode.GetSpotifyRestrictionReason()))
        {
            SpotifyNonPlayableSkipLogger.Log(
                logger,
                findEpisodeResult.FullEpisode,
                findSpotifyEpisodeRequest.Market ?? Market.CountryCode);
        }
        else if (findEpisodeResult.FullEpisode != null &&
            request.Episodes.All(x =>
                EpisodeServicePresence.SpotifyEpisodeId(x) != findEpisodeResult.FullEpisode.Id))
        {
            logger.LogInformation(
                "{EnrichName} Found matching Spotify episode: '{FullEpisodeId}' with title '{FullEpisodeName}' and release-date '{FullEpisodeReleaseDate}'.",
                nameof(Enrich),
                findEpisodeResult.FullEpisode.Id,
                findEpisodeResult.FullEpisode.Name,
                findEpisodeResult.FullEpisode.ReleaseDate);

            var catalogueInput = findEpisodeResult.FullEpisode.ToCatalogueInput(htmlSanitiser);
            ApplyResolvedCandidate(request, spotifyAdapter.Adapt(catalogueInput), enrichmentContext);
        }
        else if (findEpisodeResult.FullEpisode == null)
        {
            logger.LogWarning(
                "Spotify enrich miss: episode-id='{EpisodeId}' title='{Title}' podcast-id='{PodcastId}' podcast-name='{PodcastName}' spotify-show-id='{SpotifyShowId}' expected-release='{ExpectedRelease}' length='{Length}' youtube-discovered='{YouTubeDiscovered}' release-authority='{ReleaseAuthority}' delay='{Delay}' expensive-query='{ExpensiveQuery}'",
                request.Episode.Id,
                request.Episode.Title,
                request.Podcast.Id,
                request.Podcast.Name,
                request.Podcast.SpotifyId,
                expectedRelease,
                request.Episode.Length,
                findSpotifyEpisodeRequest.EnrichingYouTubeDiscoveredEpisode,
                request.Podcast.ReleaseAuthority,
                findSpotifyEpisodeRequest.YouTubePublishingDelay,
                findEpisodeResult.IsExpensiveQuery);
        }

        enrichmentSideEffect.OnFindComplete(request.Podcast, findEpisodeResult.IsExpensiveQuery);

        bool IsLaterReleases(SimpleEpisode item)
        {
            if (!UsualReleaseInterval.IsLaterReleasesAudio(
                    request.Podcast, request.Episode, CreateSpotifyCandidate(item), usualIntervalDays))
            {
                return false;
            }

            refusedSpotifyIds.Add(item.Id);
            return true;
        }
    }

    private static Episode CreateSpotifyCandidate(SimpleEpisode spotify)
    {
        var candidate = new Episode
        {
            Title = spotify.Name,
            Length = spotify.GetDuration(),
            ReleaseUtc = spotify.GetReleaseDate()
        };
        EpisodeServicePresence.SetSpotifyIdentity(candidate, spotify.Id);
        return candidate;
    }
}

