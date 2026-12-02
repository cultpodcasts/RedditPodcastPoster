using RedditPodcastPoster.Models.Catalogue;
using RedditPodcastPoster.Models.News;

namespace RedditPodcastPoster.Persistence.Abstractions.Repositories;

public interface INewsShowRepository : IRepository<NewsShow>, IFilterableRepository<NewsShow>
{
    Task<NewsShow?> GetNewsShow(Guid newsShowId);
    Task<int> CountByNewsOrganisationId(Guid newsOrganisationId);
    IAsyncEnumerable<NewsShow> GetByNewsOrganisationId(Guid newsOrganisationId);
    Task Delete(Guid newsShowId);

    /// <summary>
    /// Patch only the Indexer-owned flags on <see cref="NewsShow.AdditionalYouTubeChannels"/>, so a curator edit
    /// to the channel/playlist list saved during an index pass is not overwritten (same guarded set as
    /// <see cref="INewsOrganisationRepository.PatchAdditionalYouTubeChannelFlags"/>). Returns false when the
    /// NewsShow no longer exists.
    /// </summary>
    Task<bool> PatchAdditionalYouTubeChannelFlags(Guid newsShowId, IReadOnlyList<AdditionalYouTubeChannel> channels);

    /// <summary>
    /// Patch only the Indexer-owned fields (<see cref="CatalogueParentIndexerPatch"/>), so a curator edit,
    /// rename or removal saved during an index pass is not overwritten. Returns false when the NewsShow no
    /// longer exists.
    /// </summary>
    Task<bool> PatchIndexerState(Guid newsShowId, CatalogueParentIndexerPatch patch);

    /// <summary>
    /// Raise <c>latestReleased</c> to the given value only when the stored value is missing or older, in one
    /// conditional patch, so a concurrent writer that already raised it is never lowered. A stored value that is
    /// already as new counts as done. Returns false when the NewsShow no longer exists.
    /// </summary>
    Task<bool> RaiseLatestReleased(Guid newsShowId, DateTime latestReleased);
}
