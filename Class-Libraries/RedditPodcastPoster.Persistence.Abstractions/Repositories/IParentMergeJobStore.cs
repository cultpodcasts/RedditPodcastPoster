using RedditPodcastPoster.Models.Catalogue;

namespace RedditPodcastPoster.Persistence.Abstractions.Repositories;

/// <summary>Status of parent merges (#1921), one document per merge.</summary>
public interface IParentMergeJobStore
{
    /// <returns>The job, or null when there is none (never written, or expired).</returns>
    Task<ParentMergeJob?> Get(Guid mergeId);

    Task Save(ParentMergeJob job);
}
