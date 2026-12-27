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
    /// Set only the denormalised <see cref="NewsShow.NewsOrganisationName"/> (one <c>/newsOrganisationName</c> patch),
    /// for the organisation rename cascade (#1650). Unlike <see cref="IRepository{TEntity}.Save"/> it cannot overwrite
    /// the indexer-owned <c>lastIndexed</c> / <c>latestReleased</c> / <c>indexing</c> members or a concurrent curator
    /// edit, and repeating it with the same name is a no-op. Returns false when the NewsShow no longer exists.
    /// </summary>
    Task<bool> PatchNewsOrganisationName(Guid newsShowId, string newsOrganisationName);

    /// <summary>
    /// Set only <see cref="NewsShow.Name"/> and <see cref="NewsShow.FileKey"/> (one patch of those two members), for the
    /// news show rename (#1414). Unlike <see cref="IRepository{TEntity}.Save"/> it cannot overwrite the indexer-owned
    /// <c>lastIndexed</c> / <c>latestReleased</c> / <c>indexing</c> members or a concurrent curator edit, and repeating
    /// it with the same values is a no-op. Returns false when the NewsShow no longer exists.
    /// </summary>
    Task<bool> PatchRename(Guid newsShowId, string name, string fileKey);

    /// <summary>
    /// Raise <c>latestReleased</c> to the given value only when the stored value is missing or older, in one
    /// conditional patch, so a concurrent writer that already raised it is never lowered. A stored value that is
    /// already as new counts as done. Returns false when the NewsShow no longer exists.
    /// </summary>
    Task<bool> RaiseLatestReleased(Guid newsShowId, DateTime latestReleased);
}
