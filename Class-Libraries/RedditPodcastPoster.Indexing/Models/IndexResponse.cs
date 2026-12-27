namespace RedditPodcastPoster.Indexing.Models;

/// <param name="UsedPreviewHandoff">
/// True when the index saved the episodes a backlog preview had found instead of discovering them itself
/// (cultpodcasts/RedditPodcastPoster#1656): episodes published after that preview were not part of this run.
/// </param>
public record IndexResponse(
    IndexStatus IndexStatus,
    IndexedEpisode[]? UpdatedEpisodes = null,
    bool UsedPreviewHandoff = false);
