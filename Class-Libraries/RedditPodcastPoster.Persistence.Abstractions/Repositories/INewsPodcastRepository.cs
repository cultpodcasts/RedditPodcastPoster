using RedditPodcastPoster.Models.News;

namespace RedditPodcastPoster.Persistence.Abstractions.Repositories;

/// <summary>
/// News podcasts (ADR 0008), in their own <c>NewsPodcasts</c> container. <see cref="IRepository{TEntity}.Save"/>
/// refuses an id held by the <c>Podcasts</c> container; only <see cref="IParentKindTransferWriter{TParent}"/> may
/// write such an id.
/// </summary>
public interface INewsPodcastRepository : IRepository<NewsPodcast>, IFilterableRepository<NewsPodcast>
{
    Task<NewsPodcast?> GetNewsPodcast(Guid newsPodcastId);

    /// <summary>
    /// Set only the denormalised <see cref="NewsPodcast.NewsOrganisationName"/>, for the organisation rename cascade,
    /// so indexer state and curator edits are not overwritten. Returns false when the news podcast no longer exists.
    /// </summary>
    Task<bool> PatchNewsOrganisationName(Guid newsPodcastId, string newsOrganisationName);

    Task Delete(Guid newsPodcastId);
}
