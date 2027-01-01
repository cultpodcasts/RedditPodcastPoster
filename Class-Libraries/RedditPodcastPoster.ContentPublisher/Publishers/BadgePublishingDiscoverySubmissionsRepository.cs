using RedditPodcastPoster.Models.Discovery;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;

namespace RedditPodcastPoster.ContentPublisher.Publishers;

/// <summary>Republishes the submission badge data after every write that took effect (#2261).</summary>
public class BadgePublishingDiscoverySubmissionsRepository(
    IDiscoverySubmissionsRepository inner,
    IDiscoveryBadgePublisher publisher) : IDiscoverySubmissionsRepository
{
    public async Task Save(DiscoverySubmission submission, CancellationToken cancellationToken = default)
    {
        await inner.Save(submission, cancellationToken);
        await publisher.PublishSubmissions(inner);
    }

    public async Task Delete(Guid id, CancellationToken cancellationToken = default)
    {
        await inner.Delete(id, cancellationToken);
        await publisher.PublishSubmissions(inner);
    }

    public async Task<string?> TryReplace(DiscoverySubmission submission, string etag,
        CancellationToken cancellationToken = default)
    {
        var written = await inner.TryReplace(submission, etag, cancellationToken);
        if (written != null)
        {
            await publisher.PublishSubmissions(inner);
        }

        return written;
    }

    public Task<int> Count(CancellationToken cancellationToken = default) => inner.Count(cancellationToken);

    public IAsyncEnumerable<DiscoverySubmission> GetAll(CancellationToken cancellationToken = default) =>
        inner.GetAll(cancellationToken);

    public Task<DiscoverySubmission?> GetById(Guid id, CancellationToken cancellationToken = default) =>
        inner.GetById(id, cancellationToken);

    public IAsyncEnumerable<DiscoverySubmission> GetByStatus(DiscoverySubmissionStatus status,
        CancellationToken cancellationToken = default) => inner.GetByStatus(status, cancellationToken);

    public IAsyncEnumerable<DiscoverySubmission> GetBySubmitter(string submitterSubject,
        CancellationToken cancellationToken = default) => inner.GetBySubmitter(submitterSubject, cancellationToken);
}
