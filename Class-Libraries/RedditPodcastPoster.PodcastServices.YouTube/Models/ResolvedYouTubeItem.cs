using RedditPodcastPoster.Models.Episodes;
using RedditPodcastPoster.Models.Podcasts;

namespace RedditPodcastPoster.PodcastServices.YouTube.Models;

public class ResolvedYouTubeItem
{
    public ResolvedYouTubeItem(
        string showId,
        string episodeId,
        string showName,
        string showDescription,
        string publisher,
        string episodeTitle,
        string episodeDescription,
        DateTime release,
        TimeSpan duration,
        Uri url,
        bool @explicit,
        Uri? image,
        string? playlistId)
    {
        ShowId = showId;
        EpisodeId = episodeId;
        ShowName = showName;
        ShowDescription = showDescription;
        Publisher = publisher;
        EpisodeTitle = episodeTitle;
        EpisodeDescription = episodeDescription;
        Release = release;
        Duration = duration;
        Url = url;
        Explicit = @explicit;
        Image = image;
        PlaylistId = playlistId;
    }

    public ResolvedYouTubeItem(PodcastEpisode podcastEpisode)
    {
        ShowId = podcastEpisode.Podcast.YouTubeChannelId;
        EpisodeId = EpisodeServicePresence.YouTubeEpisodeId(podcastEpisode.Episode) ?? string.Empty;
        ShowName = podcastEpisode.Podcast.Name;
        Publisher = podcastEpisode.Podcast.PublisherName;
        EpisodeTitle = podcastEpisode.Episode.Title;
        EpisodeDescription = podcastEpisode.Episode.Description;
        Release = podcastEpisode.Episode.ReleaseUtc;
        Duration = podcastEpisode.Episode.Length;
        Explicit = podcastEpisode.Episode.Explicit;
        Url = EpisodeServicePresence.TryGetUrl(podcastEpisode.Episode, ServiceKeys.YouTube);
        Image = EpisodeServicePresence.TryGetImage(podcastEpisode.Episode, ServiceKeys.YouTube);
        PlaylistId = podcastEpisode.Podcast.YouTubePlaylistId;
    }

    public string ShowId { get; init; }
    public string EpisodeId { get; init; }
    public string ShowName { get; init; }
    public string ShowDescription { get; init; } = string.Empty;
    public string Publisher { get; init; }
    public string EpisodeTitle { get; init; }
    public string EpisodeDescription { get; init; }
    public DateTime Release { get; init; }
    public TimeSpan Duration { get; init; }
    public Uri? Url { get; init; }
    public bool Explicit { get; init; }
    public Uri? Image { get; init; }
    public string? PlaylistId { get; init; }

    /// <summary>YouTube's declared audio language (snippet defaultAudioLanguage, else defaultLanguage), e.g. nl or nl-NL. Null when YouTube declares none (#1926).</summary>
    public string? DefaultAudioLanguage { get; init; }
}
