using RedditPodcastPoster.EntitySearchIndexer.Models;
using RedditPodcastPoster.Indexing.Models;

namespace Api.Models;

public enum PodcastIndexStatus
{
    Ok,
    NotFound,
    BadRequest,
    Failed,

    /// <summary>Another index already holds this podcast's lease (HTTP 409).</summary>
    AlreadyRunning,

    /// <summary>The preview hand-off expired or was missing when confirming a preview (HTTP 409).</summary>
    PreviewExpired,

    /// <summary>The on-demand time budget cut the index off (HTTP 504).</summary>
    TimedOut
}

/// <summary>
/// Command input for <c>POST podcast/index/{name}/backlog</c>. When <paramref name="RequirePreview"/> is true,
/// the confirm expects a live preview hand-off and returns <see cref="PodcastIndexStatus.PreviewExpired"/> rather
/// than falling back to a slow full catalogue walk (#1656). <paramref name="PreferRespondAsync"/> is the
/// <c>Prefer: respond-async</c> header (#1842): the caller wants the 202 job and never the TEMPORARY inline path.
/// </summary>
public sealed record PodcastBacklogIndexRequest(
    string PodcastName,
    bool RequirePreview = false,
    bool PreferRespondAsync = false);

public record PodcastIndexResult(
    PodcastIndexStatus Status,
    IndexResponse? IndexResponse = null,
    EntitySearchIndexerResponse? SearchIndexer = null);

/// <summary>Outcome of the read-only backlog preview (cultpodcasts/RedditPodcastPoster#1433).</summary>
public record PodcastIndexPreviewResult(
    PodcastIndexStatus Status,
    IndexPreviewResponse? Preview = null);
