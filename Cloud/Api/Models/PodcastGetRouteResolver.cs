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
    IndexBacklogPreview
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
    /// <summary>Normalised podcast name when <see cref="ContinuesAs"/> is <see cref="PodcastGetContinuation.IndexBacklogPreview"/>.</summary>
    string? IndexBacklogPreviewPodcastName = null);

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

    /// <summary>
    /// Prefix of a catch-all path that is under the typed index routes (<c>podcast/index/…</c>).
    /// </summary>
    public const string IndexRoutePrefix = "index/";

    /// <summary>
    /// <c>podcast/{*podcastIdentifier}</c> (PodcastGetSlash) — used when hosts decode %2F or when
    /// the catch-all wins over the typed two-segment route.
    /// </summary>
    public static PodcastGetRouteResolution ForCatchAll(string podcastIdentifier)
    {
        if (TryParseIndexBacklogPreview(podcastIdentifier, out var backlogPodcastName))
        {
            // HandlerRequest is unused for this continuation; placeholder keeps the record shape.
            return new(
                PodcastGetFunction.PodcastGetSlash,
                PodcastGetContinuation.IndexBacklogPreview,
                PodcastGetRequest.FromRouteIdentifier(backlogPodcastName),
                IndexBacklogPreviewPodcastName: backlogPodcastName);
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

    /// <summary>
    /// When PodcastGetSlash steals <c>GET podcast/index/{name}/backlog/preview</c>, the catch-all
    /// identifier is <c>index/{name}/backlog/preview</c> (cultpodcasts/RedditPodcastPoster#1629).
    /// </summary>
    public static bool TryParseIndexBacklogPreview(string podcastIdentifier, out string podcastName)
    {
        podcastName = string.Empty;
        if (string.IsNullOrEmpty(podcastIdentifier) ||
            !podcastIdentifier.StartsWith(IndexRoutePrefix, StringComparison.OrdinalIgnoreCase) ||
            !podcastIdentifier.EndsWith(IndexBacklogPreviewSuffix, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var nameLength = podcastIdentifier.Length - IndexRoutePrefix.Length - IndexBacklogPreviewSuffix.Length;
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
