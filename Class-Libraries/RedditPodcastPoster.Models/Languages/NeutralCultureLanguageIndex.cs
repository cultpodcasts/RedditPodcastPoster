using System.Globalization;
using System.Text;

namespace RedditPodcastPoster.Models.Languages;

/// <summary>One language by ISO code with its English and native names.</summary>
internal sealed record LanguageEntry(string Code, string Iso639_3, string EnglishName, string NativeName)
{
    public static LanguageEntry From(CultureInfo culture) =>
        new(culture.TwoLetterISOLanguageName, culture.ThreeLetterISOLanguageName, culture.EnglishName,
            culture.NativeName);
}

/// <summary>
/// The lookup behind <see cref="NeutralCultureLanguageLookup"/>. Built from the platform's neutral cultures
/// plus <see cref="FallbackLanguages"/> for any code the platform did not supply. The platform source is a
/// parameter so tests can run the same rules whatever ICU data the host has.
/// </summary>
internal sealed class NeutralCultureLanguageIndex
{
    /// <summary>
    /// Alternate spellings seen in admin/R2 data or across Windows vs ICU EnglishName.
    /// Display is the spelling we keep when the alias is what matched (preserves Kiswahili in the register);
    /// null means the language's own English name.
    /// </summary>
    private static readonly IReadOnlyDictionary<string, (string Iso, string? Display)> BaseAliases =
        new Dictionary<string, (string Iso, string? Display)>(StringComparer.OrdinalIgnoreCase)
        {
            ["Kiswahili"] = ("sw", "Kiswahili"),
            ["Swahili"] = ("sw", "Swahili"),
            ["Maori"] = ("mi", "Māori")
        };

    private readonly Dictionary<string, LanguageEntry> _byEnglishName;
    private readonly Dictionary<string, LanguageEntry> _byNativeName;
    private readonly Dictionary<string, LanguageEntry> _byFoldedName = new(StringComparer.Ordinal);
    private readonly Dictionary<string, LanguageEntry> _byIso;
    private readonly Dictionary<string, (string Iso, string? Display)> _aliases;

    public NeutralCultureLanguageIndex(IEnumerable<LanguageEntry> platform)
        : this(platform, FallbackLanguages.All)
    {
    }

    public NeutralCultureLanguageIndex(IEnumerable<LanguageEntry> platform, IEnumerable<FallbackLanguage> fallbacks)
    {
        var entries = platform.ToList();
        _aliases = new Dictionary<string, (string Iso, string? Display)>(BaseAliases, StringComparer.OrdinalIgnoreCase);

        _byIso = entries
            .Where(e => !string.IsNullOrEmpty(e.Code))
            .GroupBy(e => e.Code, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

        foreach (var fallback in fallbacks)
        {
            if (_byIso.ContainsKey(fallback.Code))
            {
                // The platform supplied the code: its data wins; only the extra spellings below still apply.
            }
            else
            {
                var entry = new LanguageEntry(fallback.Code, fallback.Iso639_3, fallback.EnglishName,
                    fallback.NativeName);
                _byIso[fallback.Code] = entry;
                entries.Add(entry);
            }

            foreach (var alias in fallback.Aliases)
            {
                _aliases.TryAdd(alias, (fallback.Code, null));
            }
        }

        _byEnglishName = entries
            .GroupBy(e => e.EnglishName, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

        _byNativeName = new Dictionary<string, LanguageEntry>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in entries)
        {
            if (!string.IsNullOrWhiteSpace(entry.NativeName))
            {
                _byNativeName.TryAdd(entry.NativeName.Trim(), entry);
            }

            TryAddFold(entry.EnglishName, entry);
            TryAddFold(entry.NativeName, entry);
        }
    }

    public bool TryResolveByEnglishName(string? languageName, out string code, out string canonicalName)
    {
        code = string.Empty;
        canonicalName = string.Empty;

        if (string.IsNullOrWhiteSpace(languageName))
        {
            return false;
        }

        var trimmed = languageName.Trim();

        if (_byEnglishName.TryGetValue(trimmed, out var entry))
        {
            return Set(entry.Code, entry.EnglishName, out code, out canonicalName);
        }

        if (_byNativeName.TryGetValue(trimmed, out entry))
        {
            // Prefer NativeName so hosts where EnglishName is "Swahili" still keep "Kiswahili".
            return Set(entry.Code, entry.NativeName, out code, out canonicalName);
        }

        if (_byFoldedName.TryGetValue(FoldKey(trimmed), out entry))
        {
            return Set(entry.Code, entry.EnglishName, out code, out canonicalName);
        }

        if (_aliases.TryGetValue(trimmed, out var alias) && _byIso.TryGetValue(alias.Iso, out entry))
        {
            return Set(entry.Code, alias.Display ?? entry.EnglishName, out code, out canonicalName);
        }

        return false;
    }

    public bool TryResolveByCode(string? code, out string canonicalName)
    {
        canonicalName = string.Empty;
        if (string.IsNullOrWhiteSpace(code))
        {
            return false;
        }

        if (!_byIso.TryGetValue(code.Trim(), out var entry) || string.IsNullOrWhiteSpace(entry.EnglishName))
        {
            return false;
        }

        canonicalName = entry.EnglishName;
        return true;
    }

    public IReadOnlyList<NeutralCultureLanguage> ListAll()
    {
        var rows = new Dictionary<string, NeutralCultureLanguage>(StringComparer.OrdinalIgnoreCase);

        void Add(string code, string name)
        {
            if (string.IsNullOrWhiteSpace(code) || string.IsNullOrWhiteSpace(name))
            {
                return;
            }

            rows.TryAdd($"{code}\0{name}", new NeutralCultureLanguage(code, name));
        }

        foreach (var entry in _byIso.Values)
        {
            Add(entry.Code, entry.EnglishName);
            Add(entry.Code, entry.NativeName);
        }

        foreach (var (alias, value) in _aliases)
        {
            if (!_byIso.TryGetValue(value.Iso, out var entry))
            {
                continue;
            }

            Add(value.Iso, value.Display ?? entry.EnglishName);
            Add(value.Iso, alias);
        }

        return rows.Values
            .OrderBy(c => c.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(c => c.Code, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private void TryAddFold(string? name, LanguageEntry entry)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return;
        }

        var folded = FoldKey(name);
        if (!string.IsNullOrEmpty(folded))
        {
            _byFoldedName.TryAdd(folded, entry);
        }
    }

    private static bool Set(string derivedCode, string displayName, out string code, out string canonicalName)
    {
        code = derivedCode;
        canonicalName = displayName;
        return !string.IsNullOrEmpty(code) && !string.IsNullOrEmpty(canonicalName);
    }

    private static string FoldKey(string value)
    {
        var normalized = value.Trim().Normalize(NormalizationForm.FormD);
        var buffer = new StringBuilder(normalized.Length);
        foreach (var ch in normalized)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(ch) == UnicodeCategory.NonSpacingMark)
            {
                continue;
            }

            buffer.Append(char.ToLowerInvariant(ch));
        }

        return buffer.ToString();
    }
}
