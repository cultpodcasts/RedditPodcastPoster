using RedditPodcastPoster.Models.Podcasts;

namespace RedditPodcastPoster.AbcListen.Matching;

public static class AbcListenUrlMatcher
{
    private const string Host = "abc.net.au";

    /// <summary>An episode page: <c>/listen/programs/{show}/{slug}/{id}</c>.</summary>
    public static bool IsSubmitUrl(Uri url) => TryParse(url) is not null;

    /// <summary>The episode page without query or fragment, so the same episode is always stored as one link.</summary>
    public static Uri Canonicalize(Uri url) =>
        TryParse(url) is { } parts
            ? new Uri($"https://www.{Host}/listen/programs/{parts[2]}/{parts[3]}/{parts[4]}")
            : url;

    private static string[]? TryParse(Uri url)
    {
        if (!url.IsAbsoluteUri || ServiceCatalog.CanonicalHost(url) is not (Host or "www." + Host))
        {
            return null;
        }

        var parts = url.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        return parts.Length == 5 &&
               parts[0].Equals("listen", StringComparison.OrdinalIgnoreCase) &&
               parts[1].Equals("programs", StringComparison.OrdinalIgnoreCase) &&
               parts[4].All(char.IsAsciiDigit)
            ? parts
            : null;
    }
}
