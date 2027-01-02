using RedditPodcastPoster.Models.Episodes;
using RedditPodcastPoster.Models.Podcasts;

namespace RedditPodcastPoster.Persistence.Abstractions.Repositories;

/// <summary>
/// Both podcast kinds (ADR 0008): <see cref="Podcast"/> in the <c>Podcasts</c> container and
/// <see cref="Models.News.NewsPodcast"/> in the <c>NewsPodcasts</c> container. A caller that only wants one kind uses
/// <see cref="IPodcastRepository"/> or <see cref="INewsPodcastRepository"/>.
/// <see cref="IRepository{TEntity}.Save"/> writes to the container of the saved kind.
/// </summary>
public interface IAllPodcastRepository : IRepository<PodcastBase>, IFilterableRepository<PodcastBase>
{
    /// <summary>The podcast or news podcast with this id, or null.</summary>
    Task<PodcastBase?> GetPodcast(Guid podcastId);

    /// <summary>
    /// The parent of an episode. <see cref="Episode.NewsOrganisationId"/> set means a news podcast. Not set means
    /// the id is looked up in both kinds, because a transfer sets the episode members after it moves the parent.
    /// </summary>
    Task<PodcastBase?> GetParent(Episode episode);
}
