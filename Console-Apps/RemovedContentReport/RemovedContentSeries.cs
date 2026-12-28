namespace RemovedContentReport;

/// <summary>The series one run reports on: the parent and its items that are not already removed.</summary>
public sealed record RemovedContentSeries(
    string Label,
    string RemovedFlag,
    Guid Id,
    string Name,
    bool Removed,
    IReadOnlyList<CheckedItem> Items);

/// <summary>
/// One episode or catalogue playable as the report checks it. <see cref="OtherServices"/> are held links the report
/// cannot check (any service beyond YouTube, Spotify and Apple, or a YouTube link with no readable video id).
/// </summary>
public sealed record CheckedItem(
    Guid Id,
    string Title,
    DateTime ReleasedUtc,
    IReadOnlyList<string> YouTubeIds,
    bool HoldsSpotify,
    bool HoldsApple,
    string? SpotifyId,
    long? AppleId,
    IReadOnlyList<string> OtherServices,
    Uri? Thumbnail);
