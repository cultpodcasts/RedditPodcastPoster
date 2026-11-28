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
        int numberOfDays)
    {
        if (podcast.Removed == true || podcast.IsUnlisted())
        {
            logger.LogInformation(
                "No Podcast-Episode found ready to tweet for {Reason} podcast '{PodcastName}' with podcast-id '{PodcastId}'.",
                podcast.IsUnlisted() ? "unlisted" : "removed", podcast.Name, podcast.Id);
            return Task.FromResult(Enumerable.Empty<PodcastEpisode>());
        }

        var since = DateTimeExtensions.DaysAgo(numberOfDays);
        var podcastEpisodes = episodes
            .Select(e => new PodcastEpisode(podcast, e))
            .Where(x =>
                x.Episode.ReleaseUtc >= since &&
                x.Episode is { Removed: false, Ignored: false, Tweeted: false } &&
                !x.Episode.IsHeldForApproval() &&
                HasSocialPostableUrl(x.Podcast, x.Episode) &&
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
        if (podcast.Removed == true || podcast.IsUnlisted())
        {
            logger.LogInformation(
                "No Podcast-Episode found ready to tweet for {Reason} podcast '{PodcastName}' with podcast-id '{PodcastId}'.",
                podcast.IsUnlisted() ? "unlisted" : "removed", podcast.Name, podcast.Id);
            return Task.FromResult(Enumerable.Empty<PodcastEpisode>());
        }

        var since = DateTimeExtensions.DaysAgo(numberOfDays);
        var podcastEpisodes = episodes
            .Select(e => new PodcastEpisode(podcast, e))
            .Where(x =>
                x.Episode.ReleaseUtc >= since &&
                x.Episode is { Removed: false, Ignored: false, Tweeted: false } &&
                !x.Episode.IsHeldForApproval() &&
                HasSocialPostableUrl(x.Podcast, x.Episode) &&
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
        if (podcast.Removed == true || podcast.IsUnlisted())
        {
            logger.LogWarning(
                "No Podcast-Episode found ready to Bluesky for {Reason} podcast '{PodcastName}' with podcast-id '{PodcastId}'.",
                podcast.IsUnlisted() ? "unlisted" : "removed", podcast.Name, podcast.Id);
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
                HasSocialPostableUrl(x.Podcast, x.Episode) &&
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
        int numberOfDays)
    {
        if (podcast.Removed == true || podcast.IsUnlisted())
        {
            logger.LogWarning(
                "No Podcast-Episode found ready to Bluesky for {Reason} podcast '{PodcastName}' with podcast-id '{PodcastId}'.",
                podcast.IsUnlisted() ? "unlisted" : "removed", podcast.Name, podcast.Id);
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
                HasSocialPostableUrl(x.Podcast, x.Episode) &&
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
    /// YouTube release-authority podcasts must have a YouTube URL before social posting.
    /// Other authorities may post with Spotify or YouTube.
    /// </summary>
    private static bool HasSocialPostableUrl(Podcast podcast, Episode episode)
    {
        if (podcast.ReleaseAuthority == Service.YouTube)
        {
            return EpisodeServicePresence.HasUrl(episode, ServiceKeys.YouTube);
        }

        return EpisodeServicePresence.HasUrl(episode, ServiceKeys.YouTube) ||
               EpisodeServicePresence.HasUrl(episode, ServiceKeys.Spotify);
    }

    private bool IsReadyToPost(Podcast podcast, Episode episode, DateTime since)
    {
        // #1484: an episode held for curator approval is never posted, whatever its other flags say.
        // #1606: unlisted series are never posted.
        if (podcast.IsUnlisted() ||
            episode.Posted || episode.Ignored || episode.IsRemoved() || episode.IsHeldForApproval())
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
