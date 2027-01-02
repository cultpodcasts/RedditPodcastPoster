using System.Globalization;
using System.Net;
using Microsoft.Azure.Cosmos;
using RedditPodcastPoster.Models.Serialization;
using RedditPodcastPoster.Models.Social;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;

namespace RedditPodcastPoster.Persistence.Lookups;

/// <summary>
/// The X daily spend count lives in LookUps as a singleton partitioned by its own id (#1203). Every change is an
/// optimistic-concurrency write: the document is read with its ETag and replaced with <c>IfMatchEtag</c>, so two
/// runs racing for the last slot cannot both win (the loser re-reads and sees the cap reached). After
/// <see cref="MaxAttempts"/> lost races the reservation is refused (fail closed).
/// </summary>
public sealed class XDailyPostSpendStore(Container lookUpsContainer) : IXDailyPostSpendStore
{
    public const int MaxAttempts = 5;
    private const string DayFormat = "yyyy-MM-dd";

    private static readonly string Id = XDailyPostSpend._Id.ToString();

    public async Task<bool> TryReserveAsync(DateOnly utcDay, int cap, CancellationToken cancellationToken = default)
    {
        if (cap <= 0)
        {
            return false;
        }

        var day = utcDay.ToString(DayFormat, CultureInfo.InvariantCulture);
        for (var attempt = 0; attempt < MaxAttempts; attempt++)
        {
            var (doc, etag) = await Read(cancellationToken);
            if (doc == null)
            {
                var created = new XDailyPostSpend { Day = day, Posts = 1 };
                try
                {
                    await lookUpsContainer.CreateItemAsync(created, new PartitionKey(Id),
                        cancellationToken: cancellationToken);
                    return true;
                }
                catch (CosmosException ex) when (ex.StatusCode == HttpStatusCode.Conflict)
                {
                    continue;
                }
            }

            var comparison = string.CompareOrdinal(doc.Day, day);
            if (comparison > 0)
            {
                // The stored day is later than the caller's: the clocks disagree, so do not spend.
                return false;
            }

            var count = comparison == 0 ? doc.Posts : 0;
            if (count >= cap)
            {
                return false;
            }

            doc.Day = day;
            doc.Posts = count + 1;
            if (await TryReplace(doc, etag, cancellationToken))
            {
                return true;
            }
        }

        return false;
    }

    public async Task<int> GetPostsAsync(DateOnly utcDay, CancellationToken cancellationToken = default)
    {
        var (doc, _) = await Read(cancellationToken);
        if (doc == null)
        {
            return 0;
        }

        var comparison = string.CompareOrdinal(doc.Day, utcDay.ToString(DayFormat, CultureInfo.InvariantCulture));
        return comparison > 0 ? int.MaxValue : comparison == 0 ? doc.Posts : 0;
    }

    public async Task ReleaseAsync(DateOnly utcDay, CancellationToken cancellationToken = default)
    {
        var day = utcDay.ToString(DayFormat, CultureInfo.InvariantCulture);
        for (var attempt = 0; attempt < MaxAttempts; attempt++)
        {
            var (doc, etag) = await Read(cancellationToken);
            if (doc == null || doc.Day != day || doc.Posts <= 0)
            {
                return;
            }

            doc.Posts--;
            if (await TryReplace(doc, etag, cancellationToken))
            {
                return;
            }
        }
    }

    public async Task<DateTime?> ClaimAutomaticPostAsync(DateTime utcNow, int postsPerDay,
        CancellationToken cancellationToken = default)
    {
        if (postsPerDay <= 0)
        {
            return null;
        }

        var now = UtcDateTimes.ToUtc(utcNow);
        for (var attempt = 0; attempt < MaxAttempts; attempt++)
        {
            var (doc, etag) = await Read(cancellationToken);
            if (doc == null)
            {
                var created = new XDailyPostSpend
                {
                    Day = DateOnly.FromDateTime(now).ToString(DayFormat, CultureInfo.InvariantCulture),
                    LastAutomaticPostUtc = now
                };
                try
                {
                    await lookUpsContainer.CreateItemAsync(created, new PartitionKey(Id),
                        cancellationToken: cancellationToken);
                    return null;
                }
                catch (CosmosException ex) when (ex.StatusCode == HttpStatusCode.Conflict)
                {
                    continue;
                }
            }

            if (LatestPost(doc) is { } last)
            {
                var nextDue = XPostSpacing.NextDueUtc(last, postsPerDay);
                if (now < nextDue)
                {
                    return nextDue;
                }
            }

            doc.PreviousAutomaticPostUtc = doc.LastAutomaticPostUtc;
            doc.LastAutomaticPostUtc = now;
            if (await TryReplace(doc, etag, cancellationToken))
            {
                return null;
            }
        }

        return now;
    }

    public async Task ReleaseAutomaticPostAsync(DateTime claimedUtc, CancellationToken cancellationToken = default)
    {
        var claimed = UtcDateTimes.ToUtc(claimedUtc);
        for (var attempt = 0; attempt < MaxAttempts; attempt++)
        {
            var (doc, etag) = await Read(cancellationToken);
            if (doc?.LastAutomaticPostUtc is not { } last || UtcDateTimes.ToUtc(last) != claimed)
            {
                return;
            }

            doc.LastAutomaticPostUtc = doc.PreviousAutomaticPostUtc;
            doc.PreviousAutomaticPostUtc = null;
            if (await TryReplace(doc, etag, cancellationToken))
            {
                return;
            }
        }
    }

    public async Task RecordManualPostAsync(DateTime utcNow, CancellationToken cancellationToken = default)
    {
        var now = UtcDateTimes.ToUtc(utcNow);
        for (var attempt = 0; attempt < MaxAttempts; attempt++)
        {
            var (doc, etag) = await Read(cancellationToken);
            if (doc == null)
            {
                var created = new XDailyPostSpend
                {
                    Day = DateOnly.FromDateTime(now).ToString(DayFormat, CultureInfo.InvariantCulture),
                    LastManualPostUtc = now
                };
                try
                {
                    await lookUpsContainer.CreateItemAsync(created, new PartitionKey(Id),
                        cancellationToken: cancellationToken);
                    return;
                }
                catch (CosmosException ex) when (ex.StatusCode == HttpStatusCode.Conflict)
                {
                    continue;
                }
            }

            if (doc.LastManualPostUtc is { } last && UtcDateTimes.ToUtc(last) >= now)
            {
                return;
            }

            doc.LastManualPostUtc = now;
            if (await TryReplace(doc, etag, cancellationToken))
            {
                return;
            }
        }

        throw new InvalidOperationException(
            $"Unable to record the manual X post after {MaxAttempts} contended attempts.");
    }

    /// <summary>The later of the automatic and manual post times: what spacing counts from.</summary>
    private static DateTime? LatestPost(XDailyPostSpend doc)
    {
        DateTime? automatic = doc.LastAutomaticPostUtc is { } a ? UtcDateTimes.ToUtc(a) : null;
        DateTime? manual = doc.LastManualPostUtc is { } m ? UtcDateTimes.ToUtc(m) : null;
        return automatic == null || manual > automatic ? manual : automatic;
    }

    private async Task<(XDailyPostSpend? Doc, string? ETag)> Read(CancellationToken cancellationToken)
    {
        try
        {
            var response = await lookUpsContainer.ReadItemAsync<XDailyPostSpend>(
                Id, new PartitionKey(Id), cancellationToken: cancellationToken);
            return (response.Resource, response.ETag);
        }
        catch (CosmosException ex) when (ex.StatusCode == HttpStatusCode.NotFound)
        {
            return (null, null);
        }
    }

    private async Task<bool> TryReplace(XDailyPostSpend doc, string? etag, CancellationToken cancellationToken)
    {
        try
        {
            await lookUpsContainer.ReplaceItemAsync(doc, Id, new PartitionKey(Id),
                new ItemRequestOptions { IfMatchEtag = etag }, cancellationToken);
            return true;
        }
        catch (CosmosException ex) when (ex.StatusCode == HttpStatusCode.PreconditionFailed)
        {
            return false;
        }
    }
}
