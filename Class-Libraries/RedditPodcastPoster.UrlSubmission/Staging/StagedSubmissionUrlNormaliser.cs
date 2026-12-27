namespace RedditPodcastPoster.UrlSubmission.Staging;

/// <summary>
/// The key a staged item is found by (<see cref="StagedSubmission.NormalisedUrls"/>). Lower-cases scheme and host,
/// drops the fragment, a trailing slash and share-tracking query parameters, and keeps the query otherwise, because a
/// YouTube watch URL is identified by its <c>v</c> parameter. Path case is kept: Spotify, Apple and YouTube ids are case-sensitive.
/// </summary>
public static class StagedSubmissionUrlNormaliser
{
    private static readonly HashSet<string> TrackingKeys =
        new(StringComparer.OrdinalIgnoreCase) { "si", "feature", "pp", "fbclid", "gclid" };

    public static string Normalise(Uri url)
    {
        ArgumentNullException.ThrowIfNull(url);
        var path = url.AbsolutePath.TrimEnd('/');
        if (path.Length == 0)
        {
            path = "/";
        }

        var kept = url.Query.TrimStart('?')
            .Split('&', StringSplitOptions.RemoveEmptyEntries)
            .Where(pair =>
            {
                var key = pair.Split('=')[0];
                return !TrackingKeys.Contains(key) && !key.StartsWith("utm_", StringComparison.OrdinalIgnoreCase);
            })
            .ToArray();
        var query = kept.Length == 0 ? string.Empty : "?" + string.Join('&', kept);
        return $"{url.Scheme.ToLowerInvariant()}://{url.Host.ToLowerInvariant()}{path}{query}";
    }
}
