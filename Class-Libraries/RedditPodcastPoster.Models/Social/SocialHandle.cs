using System.Text.RegularExpressions;

namespace RedditPodcastPoster.Models.Social;

public enum SocialNetwork
{
    Twitter,
    Bluesky
}

/// <summary>
/// The one place a stored Twitter / Bluesky handle field is normalised, for every series entity
/// (podcast, news organisation, news show, TV show, film, person). A field holds a space-separated list of
/// <c>@handle</c> tokens; the posters concatenate it verbatim, so a token without its leading <c>@</c> posts as
/// plain text instead of a mention (#1897). A Bluesky handle must be dotted (a domain); a bare name is rejected by <see cref="Validate"/>, never completed. Case is kept.
/// </summary>
public static partial class SocialHandle
{
    public const int MaxTwitterNameLength = 15;

    [GeneratedRegex(@"^https?://(?:www\.|mobile\.)?(?:x|twitter)\.com/@?(?<name>[^/?#\s]+)", RegexOptions.IgnoreCase)]
    private static partial Regex TwitterUrl();

    [GeneratedRegex(@"^https?://(?:www\.)?bsky\.app/profile/@?(?<name>[^/?#\s]+)", RegexOptions.IgnoreCase)]
    private static partial Regex BlueskyUrl();

    [GeneratedRegex(@"^[A-Za-z0-9_]{1,15}$")]
    private static partial Regex TwitterName();

    // Dot-separated labels (letters, digits, inner dashes), at least two labels.
    [GeneratedRegex(@"^(?:[A-Za-z0-9](?:[A-Za-z0-9-]{0,61}[A-Za-z0-9])?\.)+[A-Za-z0-9](?:[A-Za-z0-9-]{0,61}[A-Za-z0-9])?$")]
    private static partial Regex BlueskyDomain();

    /// <summary>First path segments of twitter.com / x.com URLs that are pages, not profiles (shared with the website mirror).</summary>
    public static readonly IReadOnlySet<string> ReservedTwitterSegments = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "intent", "home", "search", "i", "hashtag", "share", "explore", "settings", "notifications", "messages",
        "login", "signup", "compose", "tos", "privacy", "about", "download", "lists", "topics"
    };

    /// <summary>
    /// Idempotent. null stays null; blank or only-<c>@</c> input gives "". Never throws (an invalid Twitter name is
    /// kept, prefixed): use <see cref="Validate"/> to reject it.
    /// </summary>
    public static string? Normalise(string? value, SocialNetwork network)
    {
        if (value == null)
        {
            return null;
        }

        return string.Join(' ', Names(value, network).Select(name => $"@{name}"));
    }

    /// <summary>The error for a Twitter name that is not 1-15 letters, digits or underscores, or a Bluesky name that is not a dotted domain (no slash, colon, space or empty label); otherwise null.</summary>
    public static string? Validate(string? value, SocialNetwork network)
    {
        if (value == null)
        {
            return null;
        }

        if (network == SocialNetwork.Bluesky)
        {
            var bad = Names(value, network).FirstOrDefault(name => !BlueskyDomain().IsMatch(name));
            return bad == null
                ? null
                : $"Invalid blueskyHandle '{bad}': a Bluesky handle is a domain of dot-separated labels such as name.bsky.social.";
        }

        var invalid = Names(value, network).FirstOrDefault(name => !TwitterName().IsMatch(name));
        return invalid == null
            ? null
            : $"Invalid twitterHandle '{invalid}': a Twitter handle is 1-{MaxTwitterNameLength} letters, digits or underscores.";
    }

    /// <summary>First validation error across a change's Twitter and Bluesky handles, or null.</summary>
    public static string? ValidateHandles(string? twitterHandle, string? blueskyHandle) =>
        Validate(twitterHandle, SocialNetwork.Twitter) ?? Validate(blueskyHandle, SocialNetwork.Bluesky);

    private static IEnumerable<string> Names(string value, SocialNetwork network)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var token in value.Split([' ', '\t', '\r', '\n', ','], StringSplitOptions.RemoveEmptyEntries))
        {
            var name = token.Trim();
            var url = (network == SocialNetwork.Twitter ? TwitterUrl() : BlueskyUrl()).Match(name);
            if (url.Success && !(network == SocialNetwork.Twitter && ReservedTwitterSegments.Contains(url.Groups["name"].Value)))
            {
                name = url.Groups["name"].Value;
            }

            name = name.TrimStart('@');
            if (network == SocialNetwork.Bluesky)
            {
                name = name.TrimEnd('.');
            }

            if (name.Length > 0 && seen.Add(name))
            {
                yield return name;
            }
        }
    }
}
