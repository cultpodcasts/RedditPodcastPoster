using System.Net;
using Google;
using Microsoft.Extensions.Logging;
using RedditPodcastPoster.PodcastServices.YouTube.Clients;
using RedditPodcastPoster.PodcastServices.YouTube.Quota;
using RemovedContentReport.Detection;

namespace RemovedContentReport;

/// <summary>
/// <c>videos.list?part=status&amp;id=...</c>, 50 ids a call, 1 quota unit a call
/// (<see cref="YouTubeQuotaCosts.VideosList"/>). Uses the CLI key and the wrapper's own key rotation on a quota
/// error. It does not use <c>IYouTubeQuotaUsageTracker</c>: that tracker persists counters to Cosmos, and this
/// tool writes nothing. The units are counted here and printed instead.
/// </summary>
public sealed class YouTubeVideoStatusReader(
    IYouTubeServiceWrapper youTubeServiceWrapper,
    ILogger<YouTubeVideoStatusReader> logger) : IYouTubeVideoStatusReader
{
    private const int MaxRotations = 10;

    public async Task<YouTubeStatusReadResult> ReadAsync(
        IEnumerable<string> videoIds,
        int maxQuotaUnits,
        CancellationToken cancellationToken = default)
    {
        var results = new Dictionary<string, YouTubeUploadSignal>(StringComparer.Ordinal);
        var calls = 0;
        var quotaExhausted = false;
        var budgetReached = false;

        foreach (var batch in YouTubeIdBatching.Batches(videoIds))
        {
            if (quotaExhausted)
            {
                MarkAll(results, batch, YouTubeUploadState.Error, "quota exhausted");
                continue;
            }

            if (calls * YouTubeQuotaCosts.VideosList >= maxQuotaUnits)
            {
                budgetReached = true;
                MarkAll(results, batch, YouTubeUploadState.NotChecked, "quota budget reached");
                continue;
            }

            var outcome = await ReadBatchAsync(batch, cancellationToken);
            calls += outcome.Calls;
            if (outcome.QuotaExhausted)
            {
                quotaExhausted = true;
                MarkAll(results, batch, YouTubeUploadState.Error, "quota exhausted");
                continue;
            }

            if (outcome.Videos is null)
            {
                MarkAll(results, batch, YouTubeUploadState.Error, outcome.FailureDetail ?? "request failed");
                continue;
            }

            var returned = outcome.Videos
                .Where(v => !string.IsNullOrWhiteSpace(v.Id))
                .GroupBy(v => v.Id, StringComparer.Ordinal)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
            foreach (var id in batch)
            {
                returned.TryGetValue(id, out var video);
                results[id] = YouTubeUploadStateMapper.FromVideo(id, video);
            }
        }

        return new YouTubeStatusReadResult(
            results, calls, calls * YouTubeQuotaCosts.VideosList, quotaExhausted, budgetReached);
    }

    private async Task<BatchOutcome> ReadBatchAsync(IReadOnlyList<string> batch, CancellationToken cancellationToken)
    {
        var calls = 0;
        for (var rotation = 0; rotation <= MaxRotations; rotation++)
        {
            try
            {
                var request = youTubeServiceWrapper.YouTubeService.Videos.List("status");
                request.Id = string.Join(",", batch);
                var response = await request.ExecuteAsync(cancellationToken);
                calls++;
                return new BatchOutcome(response.Items?.ToList() ?? [], calls, false, null);
            }
            catch (GoogleApiException ex) when (ex.HttpStatusCode == HttpStatusCode.Forbidden &&
                                                ex.Message.Contains("exceeded") && ex.Message.Contains("quota"))
            {
                logger.LogWarning(
                    "YouTube quota exceeded on key '{KeyName}'; trying to rotate the key.",
                    youTubeServiceWrapper.CurrentApplication.DisplayName);
                try
                {
                    youTubeServiceWrapper.Rotate();
                }
                catch (Exception rotateException)
                {
                    logger.LogWarning(
                        "No further YouTube key to rotate to ({Reason}); the remaining videos are reported as errors.",
                        rotateException.GetType().Name);
                    return new BatchOutcome(null, calls, true, "quota exhausted");
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // The type and status only: a Google exception message can echo the request URL, key included.
                var status = ex is GoogleApiException google ? $" {(int)google.HttpStatusCode}" : string.Empty;
                logger.LogWarning("YouTube videos.list call failed: {Reason}{Status}.", ex.GetType().Name, status);
                return new BatchOutcome(null, calls, false, $"{ex.GetType().Name}{status}");
            }
        }

        return new BatchOutcome(null, calls, true, "quota exhausted");
    }

    private static void MarkAll(
        Dictionary<string, YouTubeUploadSignal> results,
        IReadOnlyList<string> batch,
        YouTubeUploadState state,
        string detail)
    {
        foreach (var id in batch)
        {
            results[id] = new YouTubeUploadSignal(id, state, detail);
        }
    }

    private sealed record BatchOutcome(
        IReadOnlyList<Google.Apis.YouTube.v3.Data.Video>? Videos,
        int Calls,
        bool QuotaExhausted,
        string? FailureDetail);
}
