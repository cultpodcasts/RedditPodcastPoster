namespace RemovedContentReport.Detection;

/// <summary>Splits video ids into <c>videos.list</c> calls: one call, one quota unit, up to 50 ids.</summary>
public static class YouTubeIdBatching
{
    /// <summary>The YouTube Data API accepts at most 50 ids in one <c>videos.list</c> call.</summary>
    public const int BatchSize = 50;

    public static IReadOnlyList<IReadOnlyList<string>> Batches(IEnumerable<string> videoIds)
    {
        ArgumentNullException.ThrowIfNull(videoIds);
        return videoIds
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .Distinct(StringComparer.Ordinal)
            .Chunk(BatchSize)
            .Select(chunk => (IReadOnlyList<string>)chunk)
            .ToArray();
    }
}
