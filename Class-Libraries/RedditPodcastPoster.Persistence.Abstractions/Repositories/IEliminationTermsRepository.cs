using RedditPodcastPoster.Models.Subjects;

namespace RedditPodcastPoster.Persistence.Abstractions.Repositories;

public interface IEliminationTermsRepository
{
    Task<EliminationTerms> Get();
    Task Save(EliminationTerms terms);

    /// <summary>
    /// Read-modify-write of the term list under optimistic concurrency (ETag): the mutation is re-run on a fresh read
    /// whenever another writer got in first, so two curators changing the list at once never lose a change (#1975).
    /// </summary>
    Task<EliminationTermsChangeResult> Change(
        Func<IReadOnlyList<string>, EliminationTermsChange> mutation,
        CancellationToken cancellationToken = default);
}
