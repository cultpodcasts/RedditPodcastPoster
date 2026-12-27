using System.Linq.Expressions;
using RedditPodcastPoster.Models.StagedSubmissions;

namespace RedditPodcastPoster.Persistence.Repositories;

/// <summary>
/// Cosmos LINQ selectors for <see cref="StagedSubmission"/>. Kept as expressions so translation tests can prove the
/// SQL uses the stored camelCase names and string enum values.
/// </summary>
public static class StagedSubmissionCosmosFilters
{
    /// <summary>Active items (see <see cref="StagedSubmissionTtl.IsActive"/>) that cover <paramref name="normalisedUrl"/>.</summary>
    public static Expression<Func<StagedSubmission, bool>> ActiveWithNormalisedUrl(string normalisedUrl) =>
        x => x.NormalisedUrls.Contains(normalisedUrl) &&
             (x.State == StagedSubmissionState.Staged ||
              x.State == StagedSubmissionState.AwaitingSupervisorReview ||
              x.State == StagedSubmissionState.Committing);

    public static Expression<Func<StagedSubmission, bool>> InState(StagedSubmissionState state) =>
        x => x.State == state;

    public static Expression<Func<StagedSubmission, bool>> SubmittedBy(string submitterSubject) =>
        x => x.Submitter.Subject == submitterSubject;
}
