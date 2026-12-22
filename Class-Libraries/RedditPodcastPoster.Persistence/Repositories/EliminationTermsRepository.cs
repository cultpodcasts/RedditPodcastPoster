using Microsoft.Extensions.Logging;
using RedditPodcastPoster.Models.Subjects;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;

namespace RedditPodcastPoster.Persistence.Repositories;

public class EliminationTermsRepository(
    ILookupRepository lookupRepository,
    ILogger<EliminationTermsRepository> logger)
    : IEliminationTermsRepository
{
    public const int MaxAttempts = 5;

    public async Task<EliminationTerms> Get()
    {
        return (await lookupRepository.GetEliminationTerms())!;
    }

    public async Task Save(EliminationTerms terms)
    {
        await lookupRepository.SaveEliminationTerms(terms);
    }

    public async Task<EliminationTermsChangeResult> Change(
        Func<IReadOnlyList<string>, EliminationTermsChange> mutation,
        CancellationToken cancellationToken = default)
    {
        for (var attempt = 0; attempt < MaxAttempts; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var (stored, etag) = await lookupRepository.GetEliminationTermsWithETag();
            var document = stored ?? new EliminationTerms();
            var change = mutation(document.Terms);
            if (change.Rejection is not null)
            {
                return new EliminationTermsChangeResult(EliminationTermsChangeStatus.Rejected, change.Rejection);
            }

            if (change.Terms is null)
            {
                return new EliminationTermsChangeResult(EliminationTermsChangeStatus.Unchanged);
            }

            document.Terms = change.Terms.ToList();
            if (await lookupRepository.TrySaveEliminationTerms(document, etag))
            {
                return new EliminationTermsChangeResult(EliminationTermsChangeStatus.Committed);
            }

            logger.LogWarning(
                "{Method}: elimination terms changed concurrently (attempt {Attempt} of {MaxAttempts}).",
                nameof(Change), attempt + 1, MaxAttempts);
        }

        return new EliminationTermsChangeResult(EliminationTermsChangeStatus.Conflict);
    }
}
