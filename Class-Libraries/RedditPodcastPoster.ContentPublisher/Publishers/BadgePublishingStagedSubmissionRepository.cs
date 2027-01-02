using System.Linq.Expressions;
using RedditPodcastPoster.Models.StagedSubmissions;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;

namespace RedditPodcastPoster.ContentPublisher.Publishers;

/// <summary>Republishes the pending-submissions badge data after every write and reports new items (#2331).</summary>
public class BadgePublishingStagedSubmissionRepository(
    IStagedSubmissionRepository inner,
    IDiscoveryBadgePublisher publisher,
    IStagedSubmissionWaitingNotifier? notifier = null) : IStagedSubmissionRepository
{
    public async Task Save(StagedSubmission entity)
    {
        // The repository stamps CreatedAt on the first write.
        var isNew = entity.CreatedAt == default;
        await inner.Save(entity);
        await publisher.PublishPendingSubmissions(inner);
        if (isNew && notifier != null)
        {
            await notifier.NewItem(entity);
        }
    }

    public async Task<string?> TryReplace(
        StagedSubmission submission, string etag, CancellationToken cancellationToken = default)
    {
        var replaced = await inner.TryReplace(submission, etag, cancellationToken);
        if (replaced != null)
        {
            await publisher.PublishPendingSubmissions(inner);
        }

        return replaced;
    }

    public Task<StagedSubmission?> GetById(Guid id, CancellationToken cancellationToken = default) =>
        inner.GetById(id, cancellationToken);

    public IAsyncEnumerable<StagedSubmission> GetActiveByNormalisedUrl(
        string normalisedUrl, CancellationToken cancellationToken = default) =>
        inner.GetActiveByNormalisedUrl(normalisedUrl, cancellationToken);

    public IAsyncEnumerable<StagedSubmission> GetByState(
        StagedSubmissionState state, CancellationToken cancellationToken = default) =>
        inner.GetByState(state, cancellationToken);

    public IAsyncEnumerable<StagedSubmission> GetBySubmitter(
        string submitterSubject, CancellationToken cancellationToken = default) =>
        inner.GetBySubmitter(submitterSubject, cancellationToken);

    public Task<int> Count() => inner.Count();

    public IAsyncEnumerable<StagedSubmission> GetAll() => inner.GetAll();
}
