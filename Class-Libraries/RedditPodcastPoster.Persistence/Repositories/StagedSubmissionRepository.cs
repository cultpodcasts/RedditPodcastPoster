using System.Linq.Expressions;
using System.Net;
using System.Runtime.CompilerServices;
using Microsoft.Azure.Cosmos;
using Microsoft.Azure.Cosmos.Linq;
using Microsoft.Extensions.Logging;
using RedditPodcastPoster.Models.StagedSubmissions;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;

namespace RedditPodcastPoster.Persistence.Repositories;

/// <summary>
/// <see cref="IStagedSubmissionRepository"/> over the dedicated <c>StagedSubmissions</c> container (partition = id).
/// Each write stamps <see cref="StagedSubmission.UpdatedAt"/> (and <see cref="StagedSubmission.CreatedAt"/> on the
/// first write), then sets the item <c>ttl</c> from <see cref="StagedSubmissionTtl.SecondsFor"/> and
/// <see cref="StagedSubmission.ExpiresAt"/> to match, so the expiry shown to curators is the one Cosmos enforces.
/// </summary>
public sealed class StagedSubmissionRepository(
    Container stagedSubmissionsContainer,
    TimeProvider timeProvider,
    ILogger<StagedSubmissionRepository> logger) : IStagedSubmissionRepository
{
    public async Task Save(StagedSubmission entity)
    {
        Stamp(entity);
        try
        {
            var response = await stagedSubmissionsContainer.UpsertItemAsync(
                entity, new PartitionKey(entity.Id.ToString()));
            entity.ETag = response?.ETag ?? entity.ETag;
        }
        catch (Exception ex)
        {
            logger.LogError(
                ex,
                "{method}: Failed to save staged submission '{stagedSubmissionId}' (state {state}).",
                nameof(Save),
                entity.Id,
                entity.State);
            throw;
        }
    }

    public async Task<StagedSubmission?> GetById(Guid id, CancellationToken cancellationToken = default)
    {
        try
        {
            var response = await stagedSubmissionsContainer.ReadItemAsync<StagedSubmission>(
                id.ToString(), new PartitionKey(id.ToString()), cancellationToken: cancellationToken);
            return response.Resource;
        }
        catch (CosmosException ex) when (ex.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }
    }

    public async Task<string?> TryReplace(
        StagedSubmission submission,
        string etag,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(etag);
        Stamp(submission);
        try
        {
            var response = await stagedSubmissionsContainer.ReplaceItemAsync(
                submission,
                submission.Id.ToString(),
                new PartitionKey(submission.Id.ToString()),
                new ItemRequestOptions { IfMatchEtag = etag },
                cancellationToken);
            submission.ETag = response.ETag;
            return response.ETag;
        }
        catch (CosmosException ex) when (ex.StatusCode is HttpStatusCode.PreconditionFailed or HttpStatusCode.NotFound)
        {
            return null;
        }
    }

    public IAsyncEnumerable<StagedSubmission> GetActiveByNormalisedUrl(
        string normalisedUrl,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(normalisedUrl);
        return Query(StagedSubmissionCosmosFilters.ActiveWithNormalisedUrl(normalisedUrl), cancellationToken);
    }

    public IAsyncEnumerable<StagedSubmission> GetByState(
        StagedSubmissionState state,
        CancellationToken cancellationToken = default) =>
        Query(StagedSubmissionCosmosFilters.InState(state), cancellationToken);

    public IAsyncEnumerable<StagedSubmission> GetBySubmitter(
        string submitterSubject,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(submitterSubject);
        return Query(StagedSubmissionCosmosFilters.SubmittedBy(submitterSubject), cancellationToken);
    }

    public async Task<int> Count()
    {
        var query = new QueryDefinition("SELECT VALUE COUNT(1) FROM c");
        using var iterator = stagedSubmissionsContainer.GetItemQueryIterator<int>(query);
        var total = 0;
        while (iterator.HasMoreResults)
        {
            foreach (var count in await iterator.ReadNextAsync())
            {
                total += count;
            }
        }

        return total;
    }

    public IAsyncEnumerable<StagedSubmission> GetAll() => Query(_ => true, CancellationToken.None);

    private void Stamp(StagedSubmission submission)
    {
        var now = timeProvider.GetUtcNow().UtcDateTime;
        if (submission.CreatedAt == default)
        {
            submission.CreatedAt = now;
        }

        submission.UpdatedAt = now;
        var ttl = StagedSubmissionTtl.SecondsFor(submission.State);
        submission.TimeToLiveSeconds = ttl;
        submission.ExpiresAt = now.AddSeconds(ttl);
    }

    private async IAsyncEnumerable<StagedSubmission> Query(
        Expression<Func<StagedSubmission, bool>> filter,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        using var iterator = stagedSubmissionsContainer
            .GetItemLinqQueryable<StagedSubmission>()
            .Where(filter)
            .ToFeedIterator();
        while (iterator.HasMoreResults)
        {
            foreach (var item in await iterator.ReadNextAsync(cancellationToken))
            {
                yield return item;
            }
        }
    }
}
