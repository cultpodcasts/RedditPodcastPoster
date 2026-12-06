using RedditPodcastPoster.Models.Podcasts;

namespace RedditPodcastPoster.PodcastServices.Spotify.Models;

public record FindSpotifyEpisodeRequest(
    string PodcastSpotifyId,
    string PodcastName,
    string EpisodeSpotifyId,
    string EpisodeTitle,
    DateTime? Released,
    bool HasExpensiveSpotifyEpisodesQuery,
    TimeSpan? YouTubePublishingDelay = null,
    Service? ReleaseAuthority = null,
    TimeSpan? Length = null,
    string? Market = null,
    bool EnrichingYouTubeDiscoveredEpisode = false,
    string? EpisodeDescription = null,
    string? DefaultSubject = null,
    IReadOnlyList<string>? IgnoredSubjects = null,
    string? Language = null,
    int? ShowEpisodeCount = null,
    DateTime? YouTubePublished = null,
    string? DescriptionRegex = null,
    Guid? PodcastId = null,
    Guid? EpisodeId = null,
    IReadOnlyList<EpisodeLookupMiss>? KnownMisses = null,
    string? EpisodeMatchRegex = null);
