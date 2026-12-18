namespace RedditPodcastPoster.Models.Episodes;

/// <summary>
/// Policy (Jon, 18 Dec 2026): an episode whose YouTube title carries the 📱 (U+1F4F1) mobile-version
/// indicator is a lower-quality duplicate upload and must never be indexed or ingested.
/// This is the single predicate for that rule; see docs/mobile-version-titles.md.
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
