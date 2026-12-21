using RedditPodcastPoster.UrlSubmission.Languages;

namespace EpisodeLanguageRedetectReport;

public enum LanguageVerdict
{
    /// <summary>The detector named the stored language (English counts as stored when Language is null).</summary>
    Agree,

    /// <summary>The detector named a different language and that language's word list is reviewed.</summary>
    Disagree,

    /// <summary>The detector named a different language whose word list is not native-reviewed: not authoritative.</summary>
    DisagreeUnreviewed,

    /// <summary>The detector returned null (English or not confident). Never a mismatch.</summary>
    Undetected
}

public static class LanguageComparison
{
    public static readonly IReadOnlySet<string> DefaultUnreviewed =
        new HashSet<string>(["nr", "st", "tn", "ts", "ve", "nso", "ss", "da", "no"], StringComparer.OrdinalIgnoreCase);

    /// <summary>The stored <c>Episode.Language</c> as a code: null, empty and en/en-* are English (never the podcast default).</summary>
    public static string StoredCode(string? stored)
    {
        var trimmed = stored?.Trim();
        if (string.IsNullOrEmpty(trimmed) ||
            trimmed.Equals("en", StringComparison.OrdinalIgnoreCase) ||
            trimmed.StartsWith("en-", StringComparison.OrdinalIgnoreCase))
        {
            return "en";
        }

        var dash = trimmed.IndexOf('-');
        return (dash > 0 ? trimmed[..dash] : trimmed).ToLowerInvariant();
    }

    public static string StoredLabel(string? stored) =>
        string.IsNullOrWhiteSpace(stored) ? "en (null = English)" : stored.Trim();

    public static LanguageVerdict Compare(string? stored, string? detectedCode, IReadOnlySet<string> unreviewed)
    {
        if (string.IsNullOrWhiteSpace(detectedCode))
        {
            return LanguageVerdict.Undetected;
        }

        var detected = detectedCode.Trim().ToLowerInvariant();
        if (detected == StoredCode(stored))
        {
            return LanguageVerdict.Agree;
        }

        return unreviewed.Contains(detected) ? LanguageVerdict.DisagreeUnreviewed : LanguageVerdict.Disagree;
    }
}
