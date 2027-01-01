using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using RedditPodcastPoster.Configuration.Options;
using RedditPodcastPoster.Models.Episodes;
using RedditPodcastPoster.Models.Podcasts;
using RedditPodcastPoster.PodcastServices.Abstractions;
using RedditPodcastPoster.PodcastServices.Abstractions.Extensions;
using DateTimeExtensions = RedditPodcastPoster.Configuration.Extensions.DateTimeExtensions;

namespace RedditPodcastPoster.SocialPosting.Episodes;

public class PodcastEpisodeFilter(
    IOptions<DelayedYouTubePublication> delayedYouTubePublicationSettings,
    ILogger<PodcastEpisodeFilter> logger,
    TimeProvider? timeProvider = null)
    : IPodcastEpisodeFilter
{
    private readonly TimeProvider _timeProvider = timeProvider ?? TimeProvider.System;

    private readonly DelayedYouTubePublication _delayedYouTubePublicationSettings =
        delayedYouTubePublicationSettings.Value;

    public Task<IEnumerable<PodcastEpisode>> GetMostRecentUntweetedEpisodes(
        PodcastBase podcast,
        IEnumerable<Episode> episodes,
        int numberOfDays) =>
        GetMostRecentUntweeted(podcast, episodes, numberOfDays, cataloguePlayable: false);

    public Task<IEnumerable<PodcastEpisode>> GetMostRecentUntweetedCataloguePlayables(
        PodcastBase podcast,
        IEnumerable<Episode> episodes,
        int numberOfDays) =>
        GetMostRecentUntweeted(podcast, episodes, numberOfDays, cataloguePlayable: true);

    private Task<IEnumerable<PodcastEpisode>> GetMostRecentUntweeted(
        PodcastBase podcast,
        IEnumerable<Episode> episodes,
        int numberOfDays,
        bool cataloguePlayable)
    {
        if (podcast.Removed == true)
        {
            logger.LogInformation(
                "No Podcast-Episode found ready to tweet for removed podcast '{PodcastName}' with podcast-id '{PodcastId}'.",
                podcast.Name, podcast.Id);
            return Task.FromResult(Enumerable.Empty<PodcastEpisode>());
        }

        var since = DateTimeExtensions.DaysAgo(numberOfDays);
        var podcastEpisodes = episodes
            .Select(e => new PodcastEpisode(podcast, e))
            .Where(x =>
                x.Episode.ReleaseUtc >= since &&
                x.Episode is { Removed: false, Ignored: false, Tweeted: false } &&
                !x.Episode.IsHeldForApproval() &&
                HasSocialPostableUrl(x.Podcast, x.Episode, cataloguePlayable) &&
                !x.Podcast.IsDelayedYouTubePublishing(x.Episode))
            .OrderByDescending(x => x.Episode.ReleaseUtc)
            .ToArray();
        if (!podcastEpisodes.Any())
        {
            logger.LogInformation(
                "No Podcast-Episode found ready to tweet for podcast '{PodcastName}' with podcast-id '{PodcastId}'.",
                podcast.Name, podcast.Id);
        }

        return Task.FromResult<IEnumerable<PodcastEpisode>>(podcastEpisodes);
    }

    public bool IsRecentlyExpiredDelayedPublishing(PodcastBase podcast, Episode episode)
    {
        var youTubePublishingDelay = podcast.YouTubePublishingDelay();
        if (youTubePublishingDelay > TimeSpan.Zero)
        {
            var evaluationThreshold = _delayedYouTubePublicationSettings.EvaluationThreshold;
            if (episode.Length > TimeSpan.Zero)
            {
                evaluationThreshold += episode.Length;
            }

            var isRecentlyExpiredDelayedPublishing =
                episode.ReleaseUtc.Add(youTubePublishingDelay) <= DateTime.UtcNow &&
                episode.ReleaseUtc.Add(youTubePublishingDelay.Add(evaluationThreshold)) >= DateTime.UtcNow;
            return isRecentlyExpiredDelayedPublishing;
        }

        return false;
    }

    public Task<IEnumerable<PodcastEpisode>> GetMostRecentUntweetedEpisodes(
        PodcastBase podcast,
        IEnumerable<Episode> episodes,
        bool youTubeRefreshed,
        int numberOfDays)
    {
        if (podcast.Removed == true)
        {
            logger.LogInformation(
                "No Podcast-Episode found ready to tweet for removed podcast '{PodcastName}' with podcast-id '{PodcastId}'.",
                podcast.Name, podcast.Id);
            return Task.FromResult(Enumerable.Empty<PodcastEpisode>());
        }

        var since = DateTimeExtensions.DaysAgo(numberOfDays);
        var podcastEpisodes = episodes
            .Select(e => new PodcastEpisode(podcast, e))
            .Where(x =>
                x.Episode.ReleaseUtc >= since &&
                x.Episode is { Removed: false, Ignored: false, Tweeted: false } &&
                !x.Episode.IsHeldForApproval() &&
                HasSocialPostableUrl(x.Podcast, x.Episode, cataloguePlayable: false) &&
                !x.Podcast.IsDelayedYouTubePublishing(x.Episode))
            .Where(x => EliminateItemsDueToIndexingErrors(x, youTubeRefreshed))
            .OrderByDescending(x => x.Episode.ReleaseUtc)
            .ToArray();
        if (!podcastEpisodes.Any())
        {
            logger.LogInformation(
                "No Podcast-Episode found ready to tweet for podcast '{PodcastName}' with podcast-id '{PodcastId}'.",
                podcast.Name, podcast.Id);
        }

        return Task.FromResult<IEnumerable<PodcastEpisode>>(podcastEpisodes);
    }

    public Task<IEnumerable<PodcastEpisode>> GetMostRecentBlueskyReadyEpisodes(
        PodcastBase podcast,
        IEnumerable<Episode> episodes,
        bool youTubeRefreshed,
        int numberOfDays)
    {
        if (podcast.Removed == true)
        {
            logger.LogWarning(
                "No Podcast-Episode found ready to Bluesky for removed podcast '{PodcastName}' with podcast-id '{PodcastId}'.",
                podcast.Name, podcast.Id);
            return Task.FromResult(Enumerable.Empty<PodcastEpisode>());
        }

        var since = DateTimeExtensions.DaysAgo(numberOfDays);
        var episodeArray = episodes.ToArray();
        var podcastEpisodes = episodeArray
            .Select(e => new PodcastEpisode(podcast, e))
            .Where(x =>
                x.Episode.ReleaseUtc >= since &&
                !x.Episode.BlueskyPosted &&
                x.Episode is { Removed: false, Ignored: false } &&
                !x.Episode.IsHeldForApproval() &&
                HasSocialPostableUrl(x.Podcast, x.Episode, cataloguePlayable: false) &&
                !x.Podcast.IsDelayedYouTubePublishing(x.Episode))
            .Where(x => EliminateItemsDueToIndexingErrors(x, youTubeRefreshed))
            .OrderByDescending(x => x.Episode.ReleaseUtc)
            .ToArray();
        if (!podcastEpisodes.Any())
        {
            logger.LogInformation(
                "No Podcast-Episode found ready to Bluesky for podcast '{PodcastName}' with podcast-id '{PodcastId}'. Candidate-episodes: {candidateCount}, released-since: '{releasedSince:u}', youTubeRefreshed: {youTubeRefreshed}.",
                podcast.Name, podcast.Id, episodeArray.Length, since, youTubeRefreshed);
        }

        return Task.FromResult<IEnumerable<PodcastEpisode>>(podcastEpisodes);
    }

    public Task<IEnumerable<PodcastEpisode>> GetMostRecentBlueskyReadyEpisodes(
        PodcastBase podcast,
        IEnumerable<Episode> episodes,
        int numberOfDays) =>
        GetMostRecentBlueskyReady(podcast, episodes, numberOfDays, cataloguePlayable: false);

    public Task<IEnumerable<PodcastEpisode>> GetMostRecentBlueskyReadyCataloguePlayables(
        PodcastBase podcast,
        IEnumerable<Episode> episodes,
        int numberOfDays) =>
        GetMostRecentBlueskyReady(podcast, episodes, numberOfDays, cataloguePlayable: true);

    private Task<IEnumerable<PodcastEpisode>> GetMostRecentBlueskyReady(
        PodcastBase podcast,
        IEnumerable<Episode> episodes,
        int numberOfDays,
        bool cataloguePlayable)
    {
        if (podcast.Removed == true)
        {
            logger.LogWarning(
                "No Podcast-Episode found ready to Bluesky for removed podcast '{PodcastName}' with podcast-id '{PodcastId}'.",
                podcast.Name, podcast.Id);
            return Task.FromResult(Enumerable.Empty<PodcastEpisode>());
        }

        var since = DateTimeExtensions.DaysAgo(numberOfDays);
        var episodeArray = episodes.ToArray();
        var podcastEpisodes = episodeArray
            .Select(e => new PodcastEpisode(podcast, e))
            .Where(x =>
                x.Episode.ReleaseUtc >= since &&
                !x.Episode.BlueskyPosted &&
                x.Episode is { Removed: false, Ignored: false } &&
                !x.Episode.IsHeldForApproval() &&
                HasSocialPostableUrl(x.Podcast, x.Episode, cataloguePlayable) &&
                !x.Podcast.IsDelayedYouTubePublishing(x.Episode))
            .OrderByDescending(x => x.Episode.ReleaseUtc)
            .ToArray();
        if (!podcastEpisodes.Any())
        {
            logger.LogInformation(
                "No Podcast-Episode found ready to Bluesky for podcast '{PodcastName}' with podcast-id '{PodcastId}'. Candidate-episodes: {candidateCount}, released-since: '{releasedSince:u}'.",
                podcast.Name, podcast.Id, episodeArray.Length, since);
        }

        return Task.FromResult<IEnumerable<PodcastEpisode>>(podcastEpisodes);
    }

    /// <summary>
    /// Podcast rule: YouTube release-authority podcasts must have a YouTube URL before social posting; other
    /// authorities may post with Spotify or YouTube.
    /// </summary>
    private static bool HasPodcastPostableUrl(PodcastBase podcast, Episode episode)
    {
        if (podcast.ReleaseAuthority == Service.YouTube)
        {
            return EpisodeServicePresence.HasUrl(episode, ServiceKeys.YouTube);
        }

        return EpisodeServicePresence.HasUrl(episode, ServiceKeys.YouTube) ||
               EpisodeServicePresence.HasUrl(episode, ServiceKeys.Spotify);
    }

    /// <summary>
    /// Catalogue rule (TV episode, news report, film; #1674): a YouTube release-authority parent still needs a
    /// YouTube URL, so it never posts before its YouTube upload exists. Any other parent posts with any
    /// watch/listen URL (YouTube, Spotify, Apple, Netflix, HBO Max, Discovery+, iPlayer and so on). The CultPodcasts
    /// page link is always added to a catalogue post but is not a watch/listen URL, so an item with none stays unposted.
    /// #1929 narrows the Apple case: a post that would use an Apple URL needs <c>Created</c> and may be held 6 hours
    /// from it (see <see cref="CatalogueSpotifyGrace"/>).
    /// </summary>
    private bool HasCataloguePostableUrl(PodcastBase podcast, Episode episode)
    {
        if (podcast.ReleaseAuthority == Service.YouTube)
        {
            return EpisodeServicePresence.HasUrl(episode, ServiceKeys.YouTube);
        }

        if (!EpisodeServicePresence.TryGetPreferredSocialPostUrl(episode, out _, out _))
        {
            return false;
        }

        // #1929: an Apple-URL post needs Created, and waits (bounded) for Spotify when the parent has a Spotify show.
        switch (CatalogueSpotifyGrace.Evaluate(podcast, episode, _timeProvider.GetUtcNow().UtcDateTime))
        {
            case CatalogueSpotifyGrace.AppleUrlDecision.NoCreated:
                logger.LogInformation(
                    "{NoCreatedPrefix} Not posting catalogue item with episode-id '{EpisodeId}' and episode-title '{EpisodeTitle}' of parent '{PodcastName}' (parent-id '{PodcastId}'): its post would use an Apple URL and the item has no Created stamp.",
                    CatalogueSpotifyGrace.NoCreatedLogPrefix, episode.Id, episode.Title, podcast.Name, podcast.Id);
                return false;
            case CatalogueSpotifyGrace.AppleUrlDecision.HeldForSpotify:
                logger.LogInformation(
                    "{HeldPrefix} Holding catalogue item with episode-id '{EpisodeId}' and episode-title '{EpisodeTitle}' of parent '{PodcastName}' (parent-id '{PodcastId}'): its post would use an Apple URL, the parent has a Spotify show and the item has no Spotify URL. Created '{CreatedUtc:u}', grace window '{Window}'.",
                    CatalogueSpotifyGrace.HeldLogPrefix, episode.Id, episode.Title, podcast.Name, podcast.Id,
                    episode.Created, CatalogueSpotifyGrace.Window);
                return false;
        }

        return true;
    }

    private bool HasSocialPostableUrl(PodcastBase podcast, Episode episode, bool cataloguePlayable) =>
        cataloguePlayable
            ? HasCataloguePostableUrl(podcast, episode)
            : HasPodcastPostableUrl(podcast, episode);

    private bool EliminateItemsDueToIndexingErrors(
        PodcastEpisode podcastEpisode,
        bool youTubeRefreshed)
    {
        if (!youTubeRefreshed &&
            podcastEpisode.Podcast.HasYouTubeSource() &&
            string.IsNullOrWhiteSpace(EpisodeServicePresence.YouTubeEpisodeId(podcastEpisode.Episode)))
        {
            if (podcastEpisode.Episode.ReleaseUtc.TimeOfDay > TimeSpan.Zero &&
                podcastEpisode.Podcast.YouTubePublishingDelay() >= TimeSpan.Zero &&
                DateTime.UtcNow < podcastEpisode.Episode.ReleaseUtc + podcastEpisode.Podcast.YouTubePublishingDelay())
            {
                logger.LogInformation(
                    "{EliminateItemsDueToIndexingErrorsName} Eliminating episode with episode-id '{EpisodeId}' and episode-title '{EpisodeTitle}' from podcast with podcast-id '{PodcastId}' and podcast-name '{PodcastName}' due to '{YouTubeRefreshedName}'='{YouTubeRefreshed}'.",
                    nameof(EliminateItemsDueToIndexingErrors), podcastEpisode.Episode.Id, podcastEpisode.Episode.Title,
                    podcastEpisode.Podcast.Id, podcastEpisode.Podcast.Name, nameof(youTubeRefreshed), youTubeRefreshed);
                return false;
            }
        }

        if (podcastEpisode.Podcast.HasYouTubeSource() &&
            IsRecentlyExpiredDelayedPublishing(podcastEpisode.Podcast, podcastEpisode.Episode) &&
            string.IsNullOrWhiteSpace(EpisodeServicePresence.YouTubeEpisodeId(podcastEpisode.Episode)))
        {
            logger.LogInformation(
                "{EliminateItemsDueToIndexingErrorsName} Eliminating episode with episode-id '{EpisodeId}' and episode-title '{EpisodeTitle}' from podcast with podcast-id '{PodcastId}' and podcast-name '{PodcastName}' due to Recently-Expired Delayed Publishing.",
                nameof(EliminateItemsDueToIndexingErrors), podcastEpisode.Episode.Id, podcastEpisode.Episode.Title,
                podcastEpisode.Podcast.Id, podcastEpisode.Podcast.Name);
            return false;
        }

        return true;
    }
}
