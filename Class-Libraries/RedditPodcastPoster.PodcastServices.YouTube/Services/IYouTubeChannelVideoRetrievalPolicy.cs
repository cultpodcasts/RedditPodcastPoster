using RedditPodcastPoster.Models.Podcasts;

namespace RedditPodcastPoster.PodcastServices.YouTube.Services;

public interface IYouTubeChannelVideoRetrievalPolicy
{
    bool ShouldUseUploadsPlaylist(PodcastBase podcast);

    string? GetUploadsPlaylistReason(PodcastBase podcast);
}
