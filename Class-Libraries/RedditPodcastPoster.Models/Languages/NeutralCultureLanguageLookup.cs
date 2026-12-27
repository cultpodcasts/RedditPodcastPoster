using System.Globalization;

namespace RedditPodcastPoster.Models.Languages;

/// <summary>
/// Resolves admin language names to ISO codes via .NET neutral <see cref="CultureInfo"/> data.
/// Codes come from <see cref="CultureInfo.TwoLetterISOLanguageName"/> (may be longer than 2, e.g. Filipino → fil).
/// Matching uses EnglishName, NativeName, ASCII-fold, and a small alias table so ICU/.NET display-name
/// differences (e.g. Kiswahili vs Swahili) still resolve without dropping registered languages.
/// Linux ICU has no neutral culture for siSwati (ss) and six other Southern Bantu languages that Windows has;
/// <see cref="FallbackLanguages"/> supplies those, only for a code the platform did not (docs/episode-language.md).
/// </summary>
public static class NeutralCultureLanguageLookup
{
    private static readonly Lazy<NeutralCultureLanguageIndex> Index = new(() =>
        new NeutralCultureLanguageIndex(
            CultureInfo.GetCultures(CultureTypes.NeutralCultures).Select(LanguageEntry.From)));

    public static bool TryResolveByEnglishName(
        string? languageName,
        out string code,
        out string canonicalName) =>
        Index.Value.TryResolveByEnglishName(languageName, out code, out canonicalName);

    /// <summary>English display name for a neutral ISO code (<c>is</c> → Icelandic). False when the code is unknown.</summary>
    public static bool TryResolveByCode(string? code, out string canonicalName) =>
        Index.Value.TryResolveByCode(code, out canonicalName);

    /// <summary>
    /// Neutral cultures for admin Add validation. Includes EnglishName and NativeName rows (same code)
    /// plus alias spellings so the client can resolve the same names as the server.
    /// </summary>
    public static IReadOnlyList<NeutralCultureLanguage> ListAll() => Index.Value.ListAll();
}

public sealed record NeutralCultureLanguage(string Code, string Name);
