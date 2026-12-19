using RedditPodcastPoster.Models.Discovery;

namespace RedditPodcastPoster.Models.Episodes;

/// <summary>
/// Policy (Jon, 18 Dec 2026; narrowed 19 Dec 2026, #1910): an episode whose YouTube title carries the 📱 (U+1F4F1)
/// mobile-version indicator is a lower-quality duplicate upload and must never be indexed or ingested. The emoji is only
/// used on YouTube, so the rule applies to YouTube-sourced items only.
/// <para>
/// <b>YouTube-sourced</b> means the item has a YouTube identity: an episode with a YouTube id or
/// <c>services.youtube.url</c> (<see cref="EpisodeServicePresence.YouTubeEpisodeId"/>), a discovery result with a
/// <c>urls.youtube</c>, or a submit item with a resolved YouTube item. An item that also has Spotify or Apple ids is
/// still YouTube-sourced. A Spotify- or Apple-only item whose title contains 📱 is treated as normal.
/// </para>
/// Use <see cref="AppliesTo(Episode)"/> / <see cref="AppliesTo(DiscoveryResult)"/>, never <see cref="IsMobileVersion"/>
/// alone, to decide whether to refuse. See docs/mobile-version-titles.md.
/// </summary>
public static class MobileVersionTitle
{
    /// <summary>The mobile-phone emoji (U+1F4F1), matched anywhere in the title.</summary>
    public const string Indicator = "\U0001F4F1";

    /// <summary>
    /// True when <paramref name="title"/> contains the 📱 indicator anywhere. Emoji variation selectors
    /// (U+FE0F, U+FE0E), zero-width joiners and surrounding whitespace do not change the answer because
    /// the match is on the code point itself.
    /// </summary>
    /// <summary>True when the episode is YouTube-sourced (has a YouTube id or url) and its title carries 📱.</summary>
    public static bool AppliesTo(Episode episode) =>
        EpisodeServicePresence.YouTubeEpisodeId(episode) != null && IsMobileVersion(episode.Title);

    /// <summary>True when the discovery result has a YouTube url and its episode name carries 📱.</summary>
    public static bool AppliesTo(DiscoveryResult result) =>
        result.Urls?.YouTube != null && IsMobileVersion(result.EpisodeName);

    public static bool IsMobileVersion(string? title) =>
        !string.IsNullOrEmpty(title) && title.Contains(Indicator, StringComparison.Ordinal);

    /// <summary>
    /// The title with the 📱 indicator, emoji variation selectors and zero-width joiners removed and whitespace
    /// collapsed, so a 📱 upload and its plain-titled twin compare equal (ordinal, ignoring case).
    /// </summary>
    public static string PlainTitle(string? title)
    {
        if (string.IsNullOrEmpty(title))
        {
            return string.Empty;
        }

        var stripped = title
            .Replace(Indicator, " ", StringComparison.Ordinal)
            .Replace("\uFE0F", string.Empty, StringComparison.Ordinal)
            .Replace("\uFE0E", string.Empty, StringComparison.Ordinal)
            .Replace("\u200D", string.Empty, StringComparison.Ordinal);
        return string.Join(' ', stripped.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
    }

    /// <summary>True when both titles are the same once the 📱 indicator is ignored.</summary>
    public static bool IsPlainTwinTitle(string? mobileTitle, string? candidateTitle) =>
        IsMobileVersion(mobileTitle)
        && !IsMobileVersion(candidateTitle)
        && PlainTitle(mobileTitle).Length > 0
        && string.Equals(PlainTitle(mobileTitle), PlainTitle(candidateTitle), StringComparison.OrdinalIgnoreCase);
}
