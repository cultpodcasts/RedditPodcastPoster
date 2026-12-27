using RedditPodcastPoster.Models.Catalogue;

namespace RedditPodcastPoster.Persistence.Abstractions.Repositories;

/// <summary>Rows saved before a parent merge writes anything (#1921).</summary>
public interface IParentMergeBackupStore
{
    /// <summary>
    /// Saves the row unless this merge already holds one for the same item, so a resumed merge cannot replace the
    /// saved document with one the merge has since changed.
    /// </summary>
    /// <returns>True when the row was written; false when one already existed.</returns>
    Task<bool> TryCreate(ParentMergeBackup row);

    Task<ParentMergeBackup?> Get(Guid mergeId, Guid itemId);

    IAsyncEnumerable<ParentMergeBackup> GetByMerge(Guid mergeId);

    /// <summary>Adds what the merge did to a saved row; the saved document is left as it was.</summary>
    Task RecordOutcome(Guid mergeId, Guid itemId, ParentMergeOutcome outcome);

    Task<int> Count();

    IAsyncEnumerable<ParentMergeBackup> GetAll();
}
