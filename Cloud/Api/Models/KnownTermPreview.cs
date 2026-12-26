using RedditPodcastPoster.Models.TitleCasing;

namespace Api.Models;

/// <summary>What a known-term write would do, worked out without saving (#2167).</summary>
public sealed record KnownTermPreview(
    TitleCasingRulesUpdateStatus Status,
    string Language = "",
    KnownTermEntry? Before = null,
    KnownTermEntry? After = null,
    string? Error = null);
