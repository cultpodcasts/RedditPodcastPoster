using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Amazon.S3;
using Amazon.S3.Model;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using RedditPodcastPoster.ContentPublisher.Configuration;
using RedditPodcastPoster.ContentPublisher.Models;
using RedditPodcastPoster.Models.Discovery;
using RedditPodcastPoster.Models.Serialization;
using RedditPodcastPoster.Models.StagedSubmissions;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;

namespace RedditPodcastPoster.ContentPublisher.Publishers;

public class DiscoveryBadgePublisher(
    IAmazonS3 client,
    IOptions<ContentOptions> contentOptions,
    TimeProvider timeProvider,
    ILogger<DiscoveryBadgePublisher> logger) : IDiscoveryBadgePublisher
{
    /// <summary>The statuses the supervisor queue lists, and so the badge counts.</summary>
    private static readonly DiscoverySubmissionStatus[] QueueStatuses =
    [
        DiscoverySubmissionStatus.Pending, DiscoverySubmissionStatus.ApplyFailed,
        DiscoverySubmissionStatus.PartiallyApplied, DiscoverySubmissionStatus.Applying
    ];

    private static readonly JsonSerializerOptions JsonSerializerOptions = new()
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private static readonly TimeSpan PublishTimeout = TimeSpan.FromSeconds(10);

    // Read and write under one gate per object, so an older snapshot from this instance cannot land after a newer one.
    private static readonly SemaphoreSlim SubmissionsGate = new(1, 1);
    private static readonly SemaphoreSlim HoldsGate = new(1, 1);
    private static readonly SemaphoreSlim PendingGate = new(1, 1);

    private readonly ContentOptions _contentOptions = contentOptions.Value;

    /// <summary>Lower-case hex SHA-256 of the UTF-8 Auth0 subject; the reader hashes the caller's <c>sub</c> the same way.</summary>
    public static string HashSubject(string subject) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(subject)));

    public Task PublishSubmissions(IDiscoverySubmissionsRepository source) =>
        Publish(SubmissionsGate, _contentOptions.DiscoverySubmissionBadgesKey, async c =>
        {
            var queue = new List<DiscoverySubmission>();
            foreach (var status in QueueStatuses)
            {
                await foreach (var submission in source.GetByStatus(status, c))
                {
                    queue.Add(submission);
                }
            }

            var entries = queue
                .Select(x => (
                    Submitter: HashSubject(x.SubmitterSubject),
                    Supervisors: (x.SupervisorSubjects ?? []).Select(HashSubject).Distinct()
                        .Order(StringComparer.Ordinal).ToArray()))
                .GroupBy(x => (x.Submitter, Key: string.Join(',', x.Supervisors)))
                .OrderBy(g => g.Key.Submitter, StringComparer.Ordinal)
                .ThenBy(g => g.Key.Key, StringComparer.Ordinal)
                .Select(g => new DiscoverySubmissionBadgeEntry
                {
                    Submitter = g.Key.Submitter,
                    Supervisors = g.First().Supervisors is { Length: > 0 } supervisors ? supervisors : null,
                    Count = g.Count()
                })
                .ToArray();

            return new DiscoverySubmissionBadges { PublishedAt = Now(), Entries = entries };
        });

    public Task PublishIdentityHolds(IDiscoveryIdentityHoldStore source) =>
        Publish(HoldsGate, _contentOptions.DiscoveryHoldBadgesKey, async c =>
        {
            var holds = await source.ListOpen(c);
            return new DiscoveryHoldBadges
            {
                PublishedAt = Now(),
                // Cosmos expires an item ttl seconds after its last write (_ts).
                ExpiresAt = holds
                    .Select(x => DateTime.UnixEpoch.AddSeconds(
                        x.Timestamp + (x.TimeToLiveSeconds ?? DiscoveryIdentityHold.OpenTimeToLiveSeconds)))
                    .Order()
                    .ToArray()
            };
        });

    public Task PublishPendingSubmissions(IStagedSubmissionRepository source) =>
        Publish(PendingGate, _contentOptions.PendingSubmissionBadgesKey, async c =>
        {
            async Task<DateTime[]> Expiries(StagedSubmissionState state)
            {
                var expiries = new List<DateTime>();
                await foreach (var item in source.GetByState(state, c))
                {
                    expiries.Add(UtcDateTimes.ToUtc(item.ExpiresAt));
                }

                return expiries.Order().ToArray();
            }

            return new PendingSubmissionBadges
            {
                PublishedAt = Now(),
                Staged = await Expiries(StagedSubmissionState.Staged),
                AwaitingSupervisorReview = await Expiries(StagedSubmissionState.AwaitingSupervisorReview)
            };
        });

    private DateTime Now() => timeProvider.GetUtcNow().UtcDateTime;

    private async Task Publish<T>(SemaphoreSlim gate, string key, Func<CancellationToken, Task<T>> build)
    {
        try
        {
            using var timeout = new CancellationTokenSource(PublishTimeout);
            await gate.WaitAsync(timeout.Token);
            try
            {
                var content = await build(timeout.Token);
                await client.PutObjectAsync(new PutObjectRequest
                {
                    BucketName = _contentOptions.BucketName,
                    Key = key,
                    ContentBody = JsonSerializer.Serialize(content, JsonSerializerOptions),
                    ContentType = "application/json",
                    DisablePayloadSigning = true
                }, timeout.Token);
            }
            finally
            {
                gate.Release();
            }
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to publish discovery badge data to R2. BucketName: '{BucketName}', Key: '{Key}'.",
                _contentOptions.BucketName, key);
        }
    }
}
