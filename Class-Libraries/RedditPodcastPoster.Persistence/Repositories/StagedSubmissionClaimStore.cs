using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization;
using Microsoft.Azure.Cosmos;
using Microsoft.Extensions.Logging;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;

namespace RedditPodcastPoster.Persistence.Repositories;

/// <summary>
/// <see cref="IStagedSubmissionClaimStore"/> over the <c>StagedSubmissionClaims</c> container (#1698). Follows the
/// <c>FileKeyClaims</c> precedent: <c>CreateItemAsync</c> as the conditional create, 409 = held. Unlike file-key
/// claims these are only a short lease (<see cref="LeaseSeconds"/>) around "find active, then save", so nothing is
/// ever committed or kept: the staged document is the durable record.
/// </summary>
public sealed class StagedSubmissionClaimStore(
    Container claimsContainer,
    ILogger<StagedSubmissionClaimStore> logger) : IStagedSubmissionClaimStore
{
    public const int LeaseSeconds = 120;

    public static string ClaimIdFor(string normalisedUrl)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(normalisedUrl);
        return "url:" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(normalisedUrl))).ToLowerInvariant();
    }

    public async Task<bool> TryClaim(
        IReadOnlyCollection<string> normalisedUrls, Guid stagedId, CancellationToken cancellationToken = default)
    {
        var made = new List<string>();
        try
        {
            // A stable order means two staging calls over overlapping URL sets cannot each hold half of them.
            foreach (var url in normalisedUrls.Distinct().OrderBy(x => x, StringComparer.Ordinal))
            {
                var id = ClaimIdFor(url);
                try
                {
                    await claimsContainer.CreateItemAsync(
                        new StagedSubmissionClaim { Id = id, StagedSubmissionId = stagedId, TimeToLiveSeconds = LeaseSeconds },
                        new PartitionKey(id),
                        cancellationToken: cancellationToken);
                    made.Add(url);
                }
                catch (CosmosException ex) when (ex.StatusCode == HttpStatusCode.Conflict)
                {
                    if (await HeldBy(id, stagedId, cancellationToken))
                    {
                        continue;
                    }

                    logger.LogInformation("Staging claim for {ClaimId} is held by another call; releasing {Count} made.",
                        id, made.Count);
                    await Release(made, stagedId, cancellationToken);
                    return false;
                }
            }

            return true;
        }
        catch (Exception)
        {
            // Any other failure (throttling, timeout, missing container) must not leave the claims made so far
            // blocking other calls for the whole lease. Release is best effort and never throws.
            await Release(made, stagedId, CancellationToken.None);
            throw;
        }
    }

    public async Task Release(
        IReadOnlyCollection<string> normalisedUrls, Guid stagedId, CancellationToken cancellationToken = default)
    {
        foreach (var url in normalisedUrls.Distinct())
        {
            var id = ClaimIdFor(url);
            try
            {
                if (!await HeldBy(id, stagedId, cancellationToken))
                {
                    continue;
                }

                await claimsContainer.DeleteItemAsync<StagedSubmissionClaim>(
                    id, new PartitionKey(id), cancellationToken: cancellationToken);
            }
            catch (CosmosException ex) when (ex.StatusCode == HttpStatusCode.NotFound)
            {
                // Already expired or released.
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // A claim is only a lease: a failed release must never change the staging outcome. It expires.
                logger.LogWarning(ex, "Could not release staging claim {ClaimId}; it will expire after {Seconds}s.",
                    id, LeaseSeconds);
            }
        }
    }

    private async Task<bool> HeldBy(string id, Guid stagedId, CancellationToken cancellationToken)
    {
        try
        {
            var read = await claimsContainer.ReadItemAsync<StagedSubmissionClaim>(
                id, new PartitionKey(id), cancellationToken: cancellationToken);
            return read.Resource.StagedSubmissionId == stagedId;
        }
        catch (CosmosException ex) when (ex.StatusCode == HttpStatusCode.NotFound)
        {
            return false;
        }
    }

    /// <summary>The claim item. A per-item <c>ttl</c> expires it; the container has <c>defaultTtl: -1</c>.</summary>
    public sealed class StagedSubmissionClaim
    {
        [JsonPropertyName("id")] public string Id { get; set; } = "";

        [JsonPropertyName("stagedSubmissionId")]
        public Guid StagedSubmissionId { get; set; }

        [JsonPropertyName("ttl")] public int TimeToLiveSeconds { get; set; }
    }
}
