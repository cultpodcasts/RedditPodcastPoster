using RedditPodcastPoster.Models.Episodes;
using RedditPodcastPoster.Models.Extensions;

namespace RedditPodcastPoster.UrlShortening.Services;

/// <summary>
/// The site path an episode's own short link points at (<c>{podcast}/{episodeId}</c>). The one place it is formatted:
/// <see cref="ShortnerService.Restore"/> and the first write both use it, and a caller that checks where the link
/// resolves compares with it, so the two can never drift (#1911).
/// </summary>
public static class ShortnerEpisodePath
{
    public static string For(PodcastEpisode podcastEpisode) =>
        $"{podcastEpisode.Podcast.PodcastNameInSafeUrlForm()}/{podcastEpisode.Episode.Id}";
}
