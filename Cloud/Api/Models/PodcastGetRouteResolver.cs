namespace Api.Models;

/// <summary>
/// Which Azure Function entry handled the HTTP request (App Insights "function" name).
/// </summary>
public enum PodcastGetFunction
{
    PodcastGet,
    PodcastGetWithEpisodeId,
    PodcastGetSlash
}

/// <summary>
/// Which controller method the catch-all continues into (in-process; not a second Functions host invocation).
/// </summary>
public enum PodcastGetContinuation
{
    GetByIdentifier,
    GetWithEpisodeId,
    /// <summary>
    /// Typed <c>GET podcast/index/{name}/backlog/preview</c> was stolen by the catch-all (App Insights #1629).
    /// </summary>
    IndexBacklogPreview,

    /// <summary>Typed <c>GET podcast/index/{name}/backlog/status</c> (#1668) taken by the catch-all, like the preview route.</summary>
    IndexBacklogStatus,

    /// <summary>Typed <c>GET podcast/{id}/merge-preview</c> (#2067).</summary>
    MergePreview,

    /// <summary>Typed <c>GET podcast/{id}/kind</c>, the kind-transfer status (#2067).</summary>
    KindTransferStatus,

    /// <summary>Typed <c>GET podcast/{id}/merge/{mergeId}</c>, the merge status (#1921).</summary>
    MergeStatus
}

/// <summary>
/// Resolved podcast-get routing: which function entry ran, how the controller continues, and the
/// request the get-handler / GetAsync service must receive.
/// </summary>
public sealed record PodcastGetRouteResolution(
    PodcastGetFunction InvokedFunction,
    PodcastGetContinuation ContinuesAs,
    PodcastGetRequest HandlerRequest,
    string? EpisodeRoutePodcastSegment = null,
    Guid? EpisodeRouteEpisodeId = null,
    PodcastMergeStatusQuery? MergeStatusQuery = null);

/// <summary>
/// Maps podcast GET route shapes to handler requests. Prod often selects PodcastGetSlash for
/// <c>podcast/{guid}/{guid}</c> (see App Insights), so catch-all must produce PodcastId lookups.
/// </summary>
public static class PodcastGetRouteResolver
{
    public static PodcastGetRouteResolution ForSingleSegment(string podcastIdentifier) =>
        new(
            PodcastGetFunction.PodcastGet,
            PodcastGetContinuation.GetByIdentifier,
            PodcastGetRequest.FromRouteIdentifier(podcastIdentifier));

    public static PodcastGetRouteResolution ForNameAndEpisodeId(string podcastName, Guid episodeId) =>
        new(
            PodcastGetFunction.PodcastGetWithEpisodeId,
            PodcastGetContinuation.GetWithEpisodeId,
            PodcastGetRequest.FromRouteIdentifier(podcastName, episodeId),
            podcastName,
            episodeId);

    /// <summary>
    /// Suffix of a catch-all path that is the typed backlog-preview route under <c>podcast/index/…</c>.
    /// </summary>
    public const string IndexBacklogPreviewSuffix = "/backlog/preview";

    /// <summary>Suffix of a catch-all path that is the typed backlog-confirm status route (#1668).</summary>
    public const string IndexBacklogStatusSuffix = "/backlog/status";

    /// <summary>
    /// Prefix of a catch-all path that is under the typed index routes (<c>podcast/index/…</c>).
    /// </summary>
    public const string IndexRoutePrefix = "index/";

    private const string MergePreviewSegment = "merge-preview";
    private const string KindSegment = "kind";
    private const string MergeSegment = "merge";

    /// <summary>
    /// <c>podcast/{*podcastIdentifier}</c> (PodcastGetSlash) — used when hosts decode %2F or when
    /// the catch-all wins over the typed two-segment route.
    /// </summary>
    public static PodcastGetRouteResolution ForCatchAll(string podcastIdentifier)
    {
        if (TryParseIndexBacklogPreview(podcastIdentifier, out var backlogPodcastName))
        {
            // Podcast name lives on HandlerRequest (same as other continuations).
            return new(
                PodcastGetFunction.PodcastGetSlash,
                PodcastGetContinuation.IndexBacklogPreview,
                PodcastGetRequest.FromRouteIdentifier(backlogPodcastName));
        }

        if (TryParseIndexSuffix(podcastIdentifier, IndexBacklogStatusSuffix, out var statusPodcastName))
        {
            return new(
                PodcastGetFunction.PodcastGetSlash,
                PodcastGetContinuation.IndexBacklogStatus,
                PodcastGetRequest.FromRouteIdentifier(statusPodcastName));
        }

        if (TryParseIdSuffix(podcastIdentifier, MergePreviewSegment, out var mergeTargetId))
        {
            return ForPodcastId(PodcastGetContinuation.MergePreview, mergeTargetId);
        }

        if (TryParseMergeStatus(podcastIdentifier, out var mergeStatus))
        {
            return ForPodcastId(PodcastGetContinuation.MergeStatus, mergeStatus.TargetId) with
            {
                MergeStatusQuery = mergeStatus
            };
        }

        if (TryParseIdSuffix(podcastIdentifier, KindSegment, out var kindPodcastId))
        {
            return ForPodcastId(PodcastGetContinuation.KindTransferStatus, kindPodcastId);
        }

        if (PodcastEpisodePathParser.TrySplitTrailingEpisodeId(
                podcastIdentifier, out var podcastSegment, out var episodeId))
        {
            return new(
                PodcastGetFunction.PodcastGetSlash,
                PodcastGetContinuation.GetWithEpisodeId,
                PodcastGetRequest.FromRouteIdentifier(podcastSegment, episodeId),
                podcastSegment,
                episodeId);
        }

        return new(
            PodcastGetFunction.PodcastGetSlash,
            PodcastGetContinuation.GetByIdentifier,
            PodcastGetRequest.FromRouteIdentifier(podcastIdentifier));
    }

    private static PodcastGetRouteResolution ForPodcastId(PodcastGetContinuation continuation, Guid podcastId) =>
        new(
            PodcastGetFunction.PodcastGetSlash,
            continuation,
            PodcastGetRequest.FromRouteIdentifier(podcastId.ToString()));

    /// <summary>Exactly <c>{guid}/{segment}</c>, so a name that contains '/' still resolves as a name.</summary>
    private static bool TryParseIdSuffix(string podcastIdentifier, string segment, out Guid podcastId)
    {
        podcastId = Guid.Empty;
        var parts = podcastIdentifier.Split('/');
        return parts.Length == 2 &&
               string.Equals(parts[1], segment, StringComparison.OrdinalIgnoreCase) &&
               Guid.TryParse(parts[0], out podcastId);
    }

    /// <summary>Exactly <c>{guid}/merge/{guid}</c>.</summary>
    private static bool TryParseMergeStatus(string podcastIdentifier, out PodcastMergeStatusQuery query)
    {
        var parts = podcastIdentifier.Split('/');
        var mergeId = Guid.Empty;
        var targetId = Guid.Empty;
        var matched = parts.Length == 3 &&
                      string.Equals(parts[1], MergeSegment, StringComparison.OrdinalIgnoreCase) &&
                      Guid.TryParse(parts[0], out targetId) &&
                      Guid.TryParse(parts[2], out mergeId);
        query = new PodcastMergeStatusQuery(targetId, mergeId);
        return matched;
    }

    /// <summary>
    /// When PodcastGetSlash steals <c>GET podcast/index/{name}/backlog/preview</c>, the catch-all
    /// identifier is <c>index/{name}/backlog/preview</c> (cultpodcasts/RedditPodcastPoster#1629).
    /// </summary>
    public static bool TryParseIndexBacklogPreview(string podcastIdentifier, out string podcastName) =>
        TryParseIndexSuffix(podcastIdentifier, IndexBacklogPreviewSuffix, out podcastName);

    private static bool TryParseIndexSuffix(string podcastIdentifier, string suffix, out string podcastName)
    {
        podcastName = string.Empty;
        if (string.IsNullOrEmpty(podcastIdentifier) ||
            !podcastIdentifier.StartsWith(IndexRoutePrefix, StringComparison.OrdinalIgnoreCase) ||
            !podcastIdentifier.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var nameLength = podcastIdentifier.Length - IndexRoutePrefix.Length - suffix.Length;
        if (nameLength <= 0)
        {
            return false;
        }

        var nameSpan = podcastIdentifier.AsSpan(IndexRoutePrefix.Length, nameLength);
        // Trim a trailing slash left between the name and /backlog/preview if the client sent one.
        if (nameSpan[^1] == '/')
        {
            nameSpan = nameSpan[..^1];
        }

        if (nameSpan.IsEmpty)
        {
            return false;
        }

        podcastName = PodcastRouteNameNormalizer.Normalize(nameSpan.ToString());
        return podcastName.Length > 0;
    }
}
