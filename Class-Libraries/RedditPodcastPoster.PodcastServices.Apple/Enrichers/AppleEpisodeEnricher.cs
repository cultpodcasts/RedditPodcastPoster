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
using RedditPodcastPoster.PodcastServices.Apple.Extensions;
using RedditPodcastPoster.PodcastServices.Apple.Factories;
using RedditPodcastPoster.PodcastServices.Apple.Models;
using RedditPodcastPoster.PodcastServices.Apple.Resolvers;
using RedditPodcastPoster.PodcastServices.Abstractions.Models;

namespace RedditPodcastPoster.PodcastServices.Apple.Enrichers;

public class AppleEpisodeEnricher(
    IApplePodcastEnricher applePodcastEnricher,
    IAppleEpisodeResolver appleEpisodeResolver,
    IEpisodePlatformMatcher platformMatcher,
    IEpisodeCatalogueAdapter<AppleCatalogueInput> appleAdapter,
    IPlatformEnrichmentApplicator enrichmentApplicator,
    ICatalogueLookupMisses lookupMisses,
    ILogger<AppleEpisodeEnricher> logger)
    : PlatformEpisodeEnricherTemplate(enrichmentApplicator), IAppleEpisodeEnricher
{
    public async Task Enrich(
        EnrichmentRequest request,
        IndexingContext indexingContext,
        EnrichmentContext enrichmentContext)
    {
        if (request.Podcast.AppleId == null)
        {
            await applePodcastEnricher.AddId(request.Podcast);
        }

        if (request.Podcast.AppleId == null)
        {
            return;
        }

        var findAppleEpisodeRequest = FindAppleEpisodeRequestFactory.Create(
            request.Podcast,
            request.Episode,
            lookupMisses.GetKnown(request.Podcast.Id));
        var probeEpisode = new Episode
        {
            Title = request.Episode.Title,
            Length = request.Episode.Length,
            ReleaseUtc = findAppleEpisodeRequest.Released ?? request.Episode.ReleaseUtc
        };
        var assignedAppleIds = request.Episodes
            .Select(x => EpisodeServicePresence.AppleEpisodeId(x))
            .Where(id => id is > 0)
            .Select(id => id!.Value)
            .ToHashSet();

        // #2141: audio a usual release interval after a video-only episode belongs to a later release.
        var usualIntervalDays = UsualReleaseInterval.Days(request.Episodes);
        var refusedAppleIds = new HashSet<long>();

        var appleItem = await appleEpisodeResolver.FindEpisode(
            findAppleEpisodeRequest,
            indexingContext,
            y => !assignedAppleIds.Contains(y.Id) &&
                 findAppleEpisodeRequest.Released.HasValue &&
                 platformMatcher.CatalogueReleaseMatches(
                     probeEpisode,
                     CreateAppleCandidate(y),
                     request.Podcast) &&
                 !IsLaterReleases(y));

        if (refusedAppleIds.Count > 0)
        {
            logger.LogWarning(
                "Apple enrich refused a later release's audio: episode-id='{EpisodeId}' podcast-id='{PodcastId}' apple-ids='{AppleIds}' usual-interval-days='{IntervalDays}'.",
                request.Episode.Id,
                request.Podcast.Id,
                string.Join(",", refusedAppleIds),
                usualIntervalDays);
        }
        if (appleItem == null || request.Episodes.Any(x =>
                EpisodeServicePresence.AppleEpisodeId(x) == appleItem.Id))
        {
            return;
        }

        logger.LogInformation(
            "Episode.ReleaseUtc.TimeOfDay: '{ReleaseTimeOfDay:G}' podcast-id '{PodcastId}' with episode with apple-id '{AppleItemId}'."
            , request.Episode.ReleaseUtc.TimeOfDay, request.Podcast.Id, appleItem.Id);

        var catalogueInput = new AppleCatalogueInput(
            appleItem.Id,
            appleItem.Title,
            appleItem.Description,
            appleItem.Duration,
            appleItem.Release,
            appleItem.Url.CleanAppleUrl(),
            appleItem.Image);
        ApplyResolvedCandidate(request, appleAdapter.Adapt(catalogueInput), enrichmentContext);

        bool IsLaterReleases(AppleEpisode item)
        {
            if (!UsualReleaseInterval.IsLaterReleasesAudio(
                    request.Podcast, request.Episode, CreateAppleCandidate(item), usualIntervalDays))
            {
                return false;
            }

            refusedAppleIds.Add(item.Id);
            return true;
        }
    }

    private static Episode CreateAppleCandidate(AppleEpisode apple)
    {
        var candidate = new Episode
        {
            Title = apple.Title,
            Length = apple.Duration,
            ReleaseUtc = apple.Release
        };
        EpisodeServicePresence.SetAppleIdentity(candidate, apple.Id);
        return candidate;
    }
}

