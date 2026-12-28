using RedditPodcastPoster.Persistence.Abstractions.Repositories;

namespace Api.Services.Episodes;

public enum EpisodeKeepAsPodcastStatus
{
    Accepted,
    NotFound,
    Conflict
}

public interface IEpisodeKeepAsPodcastService
{
    Task<EpisodeKeepAsPodcastStatus> SetAsync(Guid podcastId, Guid episodeId, bool keep);
}

/// <summary>
/// Command: sets or clears a curator's "keep as podcast" answer on an episode (#2195). Nothing public changes, so
/// search is not written.
/// </summary>
public class EpisodeKeepAsPodcastService(IEpisodeRepository episodes) : IEpisodeKeepAsPodcastService
{
    private const int Attempts = 3;

    public async Task<EpisodeKeepAsPodcastStatus> SetAsync(Guid podcastId, Guid episodeId, bool keep)
    {
        for (var attempt = 0; attempt < Attempts; attempt++)
        {
            if (await episodes.GetEpisodeWithETag(podcastId, episodeId) is not { } version)
            {
                return EpisodeKeepAsPodcastStatus.NotFound;
            }

            if (version.Item.KeepAsPodcast == keep)
            {
                return EpisodeKeepAsPodcastStatus.Accepted;
            }

            version.Item.KeepAsPodcast = keep;
            if (await episodes.TryReplace(version.Item, version.ETag))
            {
                return EpisodeKeepAsPodcastStatus.Accepted;
            }
        }

        return EpisodeKeepAsPodcastStatus.Conflict;
    }
}
