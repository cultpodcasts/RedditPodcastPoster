using RemovedContentReport.Detection;

namespace RemovedContentReport;

/// <summary>Reads the availability of YouTube videos in batches. Read-only; never writes anything.</summary>
public interface IYouTubeVideoStatusReader
{
    /// <summary>
    /// One signal per distinct id asked for. Ids beyond <paramref name="maxQuotaUnits"/> come back
    /// <see cref="YouTubeUploadState.NotChecked"/>; ids whose call failed or ran out of quota come back
    /// <see cref="YouTubeUploadState.Error"/>. Neither is ever <see cref="YouTubeUploadState.NotReturned"/>.
    /// </summary>
    Task<YouTubeStatusReadResult> ReadAsync(
        IEnumerable<string> videoIds,
        int maxQuotaUnits,
        CancellationToken cancellationToken = default);
}

public sealed record YouTubeStatusReadResult(
    IReadOnlyDictionary<string, YouTubeUploadSignal> ByVideoId,
    int Calls,
    int QuotaUnits,
    bool QuotaExhausted,
    bool BudgetReached);
