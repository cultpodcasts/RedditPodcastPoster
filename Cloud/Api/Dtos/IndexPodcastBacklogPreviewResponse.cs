using System.Text.Json.Serialization;

namespace Api.Dtos;

/// <summary>
/// Query read model for <c>GET podcast/index/{name}/backlog/preview</c>: what a backlog Index would add, counted;
/// saves nothing to the catalogue (keeps a 10-minute preview hand-off in <c>IndexPreviewHandoffs</c>,
/// cultpodcasts/RedditPodcastPoster#1433 / #1656).
/// </summary>
public class IndexPodcastBacklogPreviewResponse
{
    /// <summary>
    /// Episodes the backlog Index would add: found on YouTube, Spotify or Apple, not already stored, not owned by a
    /// film / TV / news item, not dropped by the short-episode floor, not removed by elimination terms.
    /// </summary>
    [JsonPropertyName("newEpisodeCount")]
    public required int NewEpisodeCount { get; set; }

    /// <summary>The subset of <see cref="NewEpisodeCount"/> that would be saved as ignored (e.g. ignore-all-episodes).</summary>
    [JsonPropertyName("ignoredEpisodeCount")]
    public required int IgnoredEpisodeCount { get; set; }

    /// <summary>
    /// Freshness contract of the confirm that follows this preview (#1656): the confirm saves exactly the episodes
    /// this preview found, so what it ingests matches <see cref="NewEpisodeCount"/>; episodes published after the
    /// preview are not in that run.
    /// </summary>
    public const string FreshnessNote =
        "The index will save exactly these episodes without walking the catalogue again. Episodes published after this " +
        "count are not included; the next hourly index picks them up.";

    /// <summary>
    /// When the episodes this preview found stop being available to the confirm (ISO-8601 UTC). Null when they could
    /// not be kept: the confirm then discovers for itself, which can take long enough to time out.
    /// </summary>
    [JsonPropertyName("previewExpiresUtc")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DateTime? PreviewExpiresUtc { get; set; }

    /// <summary>The freshness note, present when the preview was kept for the confirm (<see cref="PreviewExpiresUtc"/> is set).</summary>
    [JsonPropertyName("message")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Message { get; set; }
}
