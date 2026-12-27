using RedditPodcastPoster.Episodes.Matching.Candidates;
using RedditPodcastPoster.Models.Episodes;

namespace RedditPodcastPoster.PodcastServices.Abstractions.Models;

/// <summary>
/// Indexing <i>policy</i>: value-equality flags copied with <c>with</c> per podcast and compared. Run-time state of a
/// single podcast's update (its budget token and stage reporter) is not policy and lives on
/// <see cref="PodcastRunScope"/> instead (#1073).
/// </summary>
public record IndexingContext(
    DateTime? ReleasedSince = null,
    bool IndexSpotify = true,
    bool SkipYouTubeUrlResolving = false,
    bool SkipSpotifyUrlResolving = false,
    bool SkipExpensiveYouTubeQueries = true,
    bool SkipPodcastDiscovery = true,
    bool SkipExpensiveSpotifyQueries = true,
    bool SkipShortEpisodes = true,
    bool YouTubeQuotaExhausted = false)
{
    public bool SkipYouTubeUrlResolving { get; set; } = SkipYouTubeUrlResolving;
    public bool SkipSpotifyUrlResolving { get; set; } = SkipSpotifyUrlResolving;
    public bool IndexSpotify { get; set; } = IndexSpotify;
    public bool YouTubeQuotaExhausted { get; set; } = YouTubeQuotaExhausted;

    /// <summary>
    /// Look only: a lookup may repair what it loaded in memory but must not save it (#2172). Set for a signed-out
    /// queue promote and its preview, which write nothing to the catalogue.
    /// </summary>
    public bool SaveNothing { get; init; }

    /// <summary>
    /// Use-case for episode lookups (docs/catalogue-pagination.md "Episode lookup planner"). Defaults to Submit;
    /// PodcastUpdater sets Index, the Enrich CLI sets Enrich, discovery enrichers set Discovery.
    /// </summary>
    public EpisodeLookupFlow LookupFlow { get; set; } = EpisodeLookupFlow.Submit;

    /// <summary>
    /// Lets YouTube discovery read a large playlist from the channel's uploads head when its stored indexing hints
    /// allow it (docs/catalogue-pagination.md "YouTube indexing hints"). Only the hourly Cloud indexer sets this:
    /// curator re-index (Api) and backfills (Index console app) always walk the playlist in full, so they can recover
    /// an in-window episode the uploads check would not offer again. A full walk still refreshes the hints.
    /// </summary>
    public bool UseYouTubeIndexingHints { get; init; }

    /// <summary>
    /// Set only by the Api's podcast backlog index and preview (#1656 / #1655). A preview keeps the episodes it found
    /// for the confirm that follows; the confirm indexes that set instead of walking the catalogue again. When
    /// <see cref="RequireBacklogPreviewHandoff"/> is false, a missing hand-off falls back to discovering for itself;
    /// when true, a missing or expired hand-off returns <c>PreviewExpired</c> without running the slow full walk.
    /// </summary>
    public bool UseBacklogPreviewHandoff { get; init; }

    /// <summary>
    /// When true alongside <see cref="UseBacklogPreviewHandoff"/>, confirming a preview whose hand-off has expired or
    /// is missing returns <c>IndexStatus.PreviewExpired</c> instead of falling back to a full catalogue walk (#1656).
    /// Direct backlog indexes (without a preview) leave this false.
    /// </summary>
    public bool RequireBacklogPreviewHandoff { get; init; }

    /// <summary>
    /// The episodes a backlog preview found (discovered, short-episode floor applied, not yet stored). When set, a full
    /// <c>Update</c> merges and saves exactly these instead of discovering. The indexer fills it from the preview
    /// hand-off for one run; it is run input, not policy, and is never set for hourly indexing.
    /// </summary>
    public IReadOnlyList<Episode>? PreviewedEpisodes { get; init; }

    /// <summary>
    /// True for the on-demand backlog index (#1661): the confirm, with or without a live hand-off. Its
    /// <see cref="ReleasedSince"/> is the Unix epoch, so the whole stored back catalogue is "in window"; enrichment and
    /// elimination filtering are therefore scoped to the episodes the pass added or merged instead of re-enriching
    /// every stored episode inside the synchronous on-demand budget. Never true for the hourly indexer, the hub Index
    /// or the Index CLI, which keep their normal enrichment set. The stored back catalogue stays in the enrichment
    /// context (collision / known-id scope); only the enrichment targets narrow.
    /// </summary>
    public bool ScopesEnrichmentToAddedAndMerged => UseBacklogPreviewHandoff || PreviewedEpisodes is not null;

    public override string ToString()
    {
        var releasedSince = ReleasedSince.HasValue
            ? $"released-since: '{ReleasedSince:dd/MM/yyyy HH:mm:ss}'"
            : "released-since: Null";
        var indexSpotify = $"index-spotify: {IndexSpotify}";
        var bypassSpotify = $"bypass-spotify: '{SkipSpotifyUrlResolving}'";
        var bypassYouTube = $"bypass-youtube: '{SkipYouTubeUrlResolving}'";
        var bypassExpensiveSpotify = $"bypass-expensive-spotify-queries: '{SkipExpensiveSpotifyQueries}'";
        var bypassExpensiveYouTube = $"bypass-expensive-youtube-queries: '{SkipExpensiveYouTubeQueries}'";
        var skipPodcastDiscovery = $"skip-podcast-discovery: '{SkipPodcastDiscovery}'";
        var skipShortEpisodes = $"skip-short-episodes: '{SkipShortEpisodes}'";
        var lookupFlow = $"lookup-flow: '{LookupFlow}'";
        var useYouTubeIndexingHints = $"use-youtube-indexing-hints: '{UseYouTubeIndexingHints}'";
        var previewHandoff =
            $"backlog-preview-handoff: '{UseBacklogPreviewHandoff}', require-backlog-preview-handoff: '{RequireBacklogPreviewHandoff}', previewed-episodes: '{PreviewedEpisodes?.Count.ToString() ?? "none"}'";
        return
            $"{nameof(IndexingContext)} Indexing with options {string.Join(", ", releasedSince, indexSpotify, bypassSpotify, bypassYouTube, bypassExpensiveSpotify, bypassExpensiveYouTube, skipPodcastDiscovery, skipShortEpisodes, lookupFlow, useYouTubeIndexingHints, previewHandoff)}.";
    }
}