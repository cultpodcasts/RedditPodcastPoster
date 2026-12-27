using RedditPodcastPoster.Configuration.Options;
using RedditPodcastPoster.PodcastServices.Abstractions.Models;

namespace Api.Services;

/// <summary>
/// The indexing context for a curator's on-demand "Index" (podcast, TV show or news organisation): every resolver and
/// expensive query on, Spotify indexed, no podcast discovery, and no YouTube indexing hints (only the hourly indexer
/// may read large playlists from the uploads head; a curator index always walks them in full).
/// </summary>
/// <remarks>
/// <see cref="Create"/> uses <see cref="IndexerOptions.ReleasedDaysAgo"/> (prod: 2).
/// <see cref="CreateBacklog"/> sets <see cref="IndexingContext.ReleasedSince"/> to
/// <see cref="BacklogReleasedSince"/> (Unix epoch UTC) so <c>PodcastUpdater</c> accepts the context while provider
/// pagination still walks essentially the full catalogue (docs/catalogue-pagination.md). Same on-demand HTTP budget
/// still applies — a long walk may 504 TimedOut (cultpodcasts/RedditPodcastPoster#1310).
/// </remarks>
public static class CuratorIndexingContext
{
    /// <summary>
    /// Cold-start / backlog floor: far enough in the past that newest-first pagination stops only before real
    /// catalogue history, and Cosmos loads episodes on or after this instant. Must be non-null —
    /// <c>PodcastUpdater.Update</c> throws when <see cref="IndexingContext.ReleasedSince"/> is unset.
    /// </summary>
    public static readonly DateTime BacklogReleasedSince = DateTime.UnixEpoch;

    public static IndexingContext Create(IndexerOptions indexerOptions)
    {
        if (indexerOptions.ReleasedDaysAgo == null)
        {
            throw new InvalidOperationException("Unable to index with null released-days-ago.");
        }

        return ApplyCuratorFlags(indexerOptions.ToIndexingContext());
    }

    /// <summary>
    /// Full-catalogue curator walk: <see cref="IndexingContext.ReleasedSince"/> is
    /// <see cref="BacklogReleasedSince"/> (not the hub Index lookback). Does not read
    /// <see cref="IndexerOptions.ReleasedDaysAgo"/>.
    /// </summary>
    /// <remarks>
    /// Also sets <see cref="IndexingContext.UseBacklogPreviewHandoff"/>: the backlog preview keeps the episodes it
    /// finds and the backlog confirm saves them instead of walking the catalogue a second time, which on a large
    /// catalogue is slower than the on-demand budget (cultpodcasts/RedditPodcastPoster#1656 / #1655). When
    /// <paramref name="requirePreview"/> is true (confirming a preview), an expired or missing hand-off returns
    /// <c>PreviewExpired</c> instead of running the slow full walk.
    /// </remarks>
    public static IndexingContext CreateBacklog(bool requirePreview = false) =>
        ApplyCuratorFlags(new IndexingContext(ReleasedSince: BacklogReleasedSince)) with
        {
            UseBacklogPreviewHandoff = true,
            RequireBacklogPreviewHandoff = requirePreview
        };

    private static IndexingContext ApplyCuratorFlags(IndexingContext baseline) =>
        baseline with
        {
            IndexSpotify = true,
            SkipSpotifyUrlResolving = false,
            SkipYouTubeUrlResolving = false,
            SkipExpensiveYouTubeQueries = false,
            SkipExpensiveSpotifyQueries = false,
            SkipPodcastDiscovery = true
        };
}
