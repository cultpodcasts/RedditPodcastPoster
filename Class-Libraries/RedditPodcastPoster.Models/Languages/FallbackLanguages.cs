namespace RedditPodcastPoster.Models.Languages;

/// <summary>A language the platform's <see cref="System.Globalization.CultureInfo"/> data may lack.</summary>
/// <param name="Code">ISO 639-1 code, or the ISO 639-3 code where 639-1 has none (the lookup key).</param>
/// <param name="Iso639_3">ISO 639-3 code (<see cref="System.Globalization.CultureInfo.ThreeLetterISOLanguageName"/>).</param>
/// <param name="EnglishName">Windows <c>CultureInfo.EnglishName</c>, kept so register data matches across hosts.</param>
/// <param name="NativeName">Windows <c>CultureInfo.NativeName</c>.</param>
/// <param name="Aliases">Other accepted spellings: ISO 639-3 reference names, common endonyms.</param>
internal sealed record FallbackLanguage(
    string Code,
    string Iso639_3,
    string EnglishName,
    string NativeName,
    IReadOnlyList<string> Aliases);

/// <summary>
/// Southern Bantu languages the Linux ICU data (Ubuntu 24.04, libicu 74.2; the Azure Functions Flex
/// Consumption host) has no neutral culture for, although Windows does. Merged only for a code the
/// platform did not supply, so Windows results are unchanged and a future ICU that has the code takes over.
/// See docs/episode-language.md (Linux ICU gap). Nothing is invented: names are Windows' own output
/// and codes/reference names are ISO 639-3 (SIL); the PR body cites each.
/// </summary>
internal static class FallbackLanguages
{
    public const string Swati = "ss";
    public const string SouthNdebele = "nr";
    public const string SouthernSotho = "st";
    public const string Tswana = "tn";
    public const string Tsonga = "ts";
    public const string Venda = "ve";
    public const string NorthernSotho = "nso";

    public static IReadOnlyList<FallbackLanguage> All { get; } =
    [
        new(Swati, "ssw", "siSwati", "siSwati", ["Swati", "Swazi", "Siswati"]),
        new(SouthNdebele, "nbl", "South Ndebele", "South Ndebele", ["Southern Ndebele", "isiNdebele"]),
        new(SouthernSotho, "sot", "Sesotho", "Sesotho", ["Southern Sotho"]),
        new(Tswana, "tsn", "Setswana", "Setswana", ["Tswana"]),
        new(Tsonga, "tso", "Xitsonga", "Xitsonga", ["Tsonga"]),
        new(Venda, "ven", "Venda", "Venda", ["Tshivenda"]),
        new(NorthernSotho, "nso", "Sesotho sa Leboa", "Sesotho sa Leboa", ["Northern Sotho", "Pedi", "Sepedi"])
    ];
}
