using RedditPodcastPoster.Models.Podcasts;
using Api.Models;
using Microsoft.Extensions.Logging;
using DomainPodcast = RedditPodcastPoster.Models.Podcasts.Podcast;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using RedditPodcastPoster.UrlSubmission.Services;

namespace Api.Services.Podcasts;

public class PodcastGetService(
    IPodcastRepository podcastRepository,
    IEpisodeRepository episodeRepository,
    ILogger<PodcastGetService> logger) : IPodcastGetService
{
    public async Task<PodcastGetResult> GetAsync(PodcastGetRequest podcastGetRequest, CancellationToken c)
    {
        try
        {
            logger.LogInformation("{method}: Get podcast with request '{podcastGetRequest}'.", nameof(GetAsync),
                podcastGetRequest.ToString());
            var podcastResult = await GetPodcast(podcastGetRequest, c);
            if (podcastResult is { RetrievalState: PodcastRetrievalState.Found, Podcast: not null })
            {
                var hasBbcSoundsEpisode = await PodcastBbcSoundsEvidence.AnyEpisodeAsync(
                    episodeRepository,
                    podcastResult.Podcast.Id,
                    c);
                return new PodcastGetResult(
                    PodcastGetStatus.Found,
                    podcastResult.Podcast,
                    HasBbcSoundsEpisode: hasBbcSoundsEpisode);
            }

            if (podcastResult.RetrievalState == PodcastRetrievalState.NotFound)
            {
                logger.LogError("Unable to find podcast with name '{name}' and episode-id '{episodeId}'.",
                    podcastGetRequest.PodcastName, podcastGetRequest.EpisodeId);
                return new PodcastGetResult(PodcastGetStatus.NotFound);
            }

            if (podcastResult.RetrievalState == PodcastRetrievalState.Conflict)
            {
                if (podcastResult.AmbiguousPodcasts == null)
                {
                    logger.LogError(
                        "Podcast retrieval in conflict-state without ambiguous-podcasts. name: '{name}' and episode-id: '{episodeId}'.",
                        podcastGetRequest.PodcastName, podcastGetRequest.EpisodeId);
                    return new PodcastGetResult(PodcastGetStatus.Conflict);
                }

                logger.LogError("Multiple podcasts with name '{name}' and episode-id '{episodeId}', ids: {ids}.",
                    podcastGetRequest.PodcastName, podcastGetRequest.EpisodeId,
                    string.Join(", ", podcastResult.AmbiguousPodcasts));
                return new PodcastGetResult(PodcastGetStatus.Conflict, AmbiguousPodcasts: podcastResult.AmbiguousPodcasts);
            }

            return new PodcastGetResult(PodcastGetStatus.Failed);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "{method}: Failed to index-podcast.", nameof(GetAsync));
            return new PodcastGetResult(PodcastGetStatus.Failed);
        }
    }

    private async Task<PodcastWrapper> GetPodcast(PodcastGetRequest podcastGetRequest, CancellationToken c)
    {
        if (podcastGetRequest.PodcastId != null)
        {
            var podcast = await podcastRepository.GetPodcast(podcastGetRequest.PodcastId.Value);
            if (podcast == null)
            {
                return new PodcastWrapper(null, PodcastRetrievalState.NotFound);
            }

            return new PodcastWrapper(podcast, PodcastRetrievalState.Found);
        }

        var podcasts = (await PodcastNameAttachLookup.FindByName(
            podcastRepository,
            podcastGetRequest.PodcastName ?? string.Empty,
            c)).ToList();
        if (!podcasts.Any())
        {
            return new PodcastWrapper(null, PodcastRetrievalState.NotFound);
        }

        if (podcasts.Count == 1)
        {
            return new PodcastWrapper(podcasts.Single(), PodcastRetrievalState.Found);
        }

        if (podcastGetRequest.EpisodeId.HasValue)
        {
            foreach (var candidatePodcast in podcasts)
            {
                var episode =
                    await episodeRepository.GetEpisode(candidatePodcast.Id, podcastGetRequest.EpisodeId.Value);
                if (episode != null)
                {
                    return new PodcastWrapper(candidatePodcast, PodcastRetrievalState.Found);
                }
            }
        }

        // Browse convenience only: if exactly one duplicate has Spotify/Apple/YouTube ids,
        // treat that row as the catalogue show so GET /podcast/{name} still 200s.
        // Submit does not use this — name-only POST 409s whenever more than one row shares the name.
        var podcastsWithServiceIds = podcasts.Where(x =>
            !string.IsNullOrWhiteSpace(x.SpotifyId) ||
            x.HasYouTubeSource() ||
            x.AppleId != null).ToArray();
        if (podcastsWithServiceIds.Length == 1)
        {
            return new PodcastWrapper(podcastsWithServiceIds.Single(), PodcastRetrievalState.Found);
        }

        return new PodcastWrapper(null, PodcastRetrievalState.Conflict, podcasts.Select(p => p.Id));
    }
}
