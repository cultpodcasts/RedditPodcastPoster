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
    ILogger<PodcastEpisodeFilter> logger)
    : IPodcastEpisodeFilter
{
    private readonly DelayedYouTubePublication _delayedYouTubePublicationSettings =
        delayedYouTubePublicationSettings.Value;

    public Task<IEnumerable<PodcastEpisode>> GetNewEpisodesReleasedSince(
        IEnumerable<PodcastEpisode> podcastEpisodes,
        DateTime since,
        bool youTubeRefreshed,
        bool spotifyRefreshed)
    {
        var resolvedPodcastEpisodeSince = podcastEpisodes
            .Where(x => IsReadyToPost(x.Podcast, x.Episode, since))
            .Where(x => !x.Podcast.IsDelayedYouTubePublishing(x.Episode))
            .Where(x => EliminateItemsDueToIndexingErrors(x, youTubeRefreshed, spotifyRefreshed))
            .ToArray();

        return Task.FromResult<IEnumerable<PodcastEpisode>>(resolvedPodcastEpisodeSince);
    }

    public Task<IEnumerable<PodcastEpisode>> GetMostRecentUntweetedEpisodes(
        Podcast podcast,
        IEnumerable<Episode> episodes,
        int numberOfDays) =>
        GetMostRecentUntweeted(podcast, episodes, numberOfDays, cataloguePlayable: false);

    public Task<IEnumerable<PodcastEpisode>> GetMostRecentUntweetedCataloguePlayables(
        Podcast podcast,
        IEnumerable<Episode> episodes,
        int numberOfDays) =>
        GetMostRecentUntweeted(podcast, episodes, numberOfDays, cataloguePlayable: true);

    private Task<IEnumerable<PodcastEpisode>> GetMostRecentUntweeted(
        Podcast podcast,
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

    public bool IsRecentlyExpiredDelayedPublishing(Podcast podcast, Episode episode)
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
        Podcast podcast,
        IEnumerable<Episode> episodes,
        bool youTubeRefreshed,
        bool spotifyRefreshed,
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
            .Where(x => EliminateItemsDueToIndexingErrors(x, youTubeRefreshed, spotifyRefreshed))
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
        Podcast podcast,
        IEnumerable<Episode> episodes,
        bool youTubeRefreshed,
        bool spotifyRefreshed,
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
            .Where(x => EliminateItemsDueToIndexingErrors(x, youTubeRefreshed, spotifyRefreshed))
            .OrderByDescending(x => x.Episode.ReleaseUtc)
            .ToArray();
        if (!podcastEpisodes.Any())
        {
            logger.LogInformation(
                "No Podcast-Episode found ready to Bluesky for podcast '{PodcastName}' with podcast-id '{PodcastId}'. Candidate-episodes: {candidateCount}, released-since: '{releasedSince:u}', youTubeRefreshed: {youTubeRefreshed}, spotifyRefreshed: {spotifyRefreshed}.",
                podcast.Name, podcast.Id, episodeArray.Length, since, youTubeRefreshed, spotifyRefreshed);
        }

        return Task.FromResult<IEnumerable<PodcastEpisode>>(podcastEpisodes);
    }

    public Task<IEnumerable<PodcastEpisode>> GetMostRecentBlueskyReadyEpisodes(
        Podcast podcast,
        IEnumerable<Episode> episodes,
        int numberOfDays) =>
        GetMostRecentBlueskyReady(podcast, episodes, numberOfDays, cataloguePlayable: false);

    public Task<IEnumerable<PodcastEpisode>> GetMostRecentBlueskyReadyCataloguePlayables(
        Podcast podcast,
        IEnumerable<Episode> episodes,
        int numberOfDays) =>
        GetMostRecentBlueskyReady(podcast, episodes, numberOfDays, cataloguePlayable: true);

    private Task<IEnumerable<PodcastEpisode>> GetMostRecentBlueskyReady(
        Podcast podcast,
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
    private static bool HasPodcastPostableUrl(Podcast podcast, Episode episode)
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
    /// </summary>
    private static bool HasCataloguePostableUrl(Podcast podcast, Episode episode)
    {
        if (podcast.ReleaseAuthority == Service.YouTube)
        {
            return EpisodeServicePresence.HasUrl(episode, ServiceKeys.YouTube);
        }

        return EpisodeServicePresence.TryGetPreferredSocialPostUrl(episode, out _, out _);
    }

    private static bool HasSocialPostableUrl(Podcast podcast, Episode episode, bool cataloguePlayable) =>
        cataloguePlayable
            ? HasCataloguePostableUrl(podcast, episode)
            : HasPodcastPostableUrl(podcast, episode);
    private bool IsReadyToPost(Podcast podcast, Episode episode, DateTime since)
    {
        // #1484: an episode held for curator approval is never posted, whatever its other flags say.
        if (episode.Posted || episode.Ignored || episode.IsRemoved() || episode.IsHeldForApproval())
        {
            return false;
        }

        var youTubePublishingDelay = podcast.YouTubePublishingDelay();
        if (podcast.ReleaseAuthority == Service.YouTube)
        {
            since += youTubePublishingDelay;
        }

        if (episode.ReleaseUtc >= since)
        {
            if ((!string.IsNullOrWhiteSpace(podcast.SpotifyId) &&
                 EpisodeServicePresence.HasUrl(episode, ServiceKeys.Spotify)) ||
                (string.IsNullOrWhiteSpace(podcast.SpotifyId) &&
                 podcast.AppleId != null && EpisodeServicePresence.HasUrl(episode, ServiceKeys.Apple)) ||
                (podcast.AppleId == null &&
                 podcast.HasYouTubeSource() &&
                 EpisodeServicePresence.HasUrl(episode, ServiceKeys.YouTube)) ||
                !podcast.HasYouTubeSource())
            {
                return true;
            }
        }

        var releasedSince = episode.ReleaseUtc >= since && episode.ReleaseUtc - DateTime.UtcNow < youTubePublishingDelay;

        return releasedSince || IsRecentlyExpiredDelayedPublishing(podcast, episode);
    }

    private bool EliminateItemsDueToIndexingErrors(
        PodcastEpisode podcastEpisode,
        bool youTubeRefreshed,
        bool _)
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
