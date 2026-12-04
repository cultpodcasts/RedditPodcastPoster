namespace RedditPodcastPoster.Indexing.Models;

public enum IndexStatus
{
    Unset = 0,
    NotFound,
    NotPerformed,
    Performed,

    /// <summary>Another on-demand or hourly index already holds this podcast's indexing lease.</summary>
    AlreadyRunning,

    /// <summary>The on-demand time budget cut the index off (HTTP 504); what was saved is not known at the cut.</summary>
    TimedOut,

    /// <summary>
    /// The backlog confirm required a live preview hand-off, but it expired or was missing (HTTP 409); no catalogue
    /// walk was run so the curator can count again (#1656).
    /// </summary>
    PreviewExpired
}