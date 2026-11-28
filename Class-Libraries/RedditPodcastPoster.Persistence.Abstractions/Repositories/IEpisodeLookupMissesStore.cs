using RedditPodcastPoster.Models.Podcasts;

namespace RedditPodcastPoster.Persistence.Abstractions.Repositories;

/// <summary>
/// Point-read / upsert / delete for the <see cref="EpisodeLookupMisses"/> Cosmos container (#1558).
/// One document per podcast (<c>id</c> = podcast Guid string, partition <c>/id</c>).
/// </summary>
public interface IEpisodeLookupMissesStore
{
    /// <returns>The saved miss document, or null when none exists.</returns>
    Task<EpisodeLookupMisses?> GetAsync(Guid podcastId, CancellationToken cancellationToken = default);

    Task UpsertAsync(EpisodeLookupMisses document, CancellationToken cancellationToken = default);

    Task DeleteAsync(Guid podcastId, CancellationToken cancellationToken = default);
}
