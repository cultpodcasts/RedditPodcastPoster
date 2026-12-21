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
    Undetected,

    /// <summary>The detector named a different language but the matched words are weak evidence (#1972): common short words, shared words, or a lone flag in an otherwise agreeing podcast. Not authoritative.</summary>
    DisagreeWeak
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

/// <summary>How the rest of a podcast bears on one flagged episode (#1972).</summary>
public enum PodcastAgreement
{
    /// <summary>Too few episodes (or no peers) to say.</summary>
    NotApplicable,

    /// <summary>Only this episode of at least three stored in the same language is flagged to that language: weak.</summary>
    Lone,

    /// <summary>At least two episodes, and half or more of those stored in the same language, are flagged to the same language.</summary>
    Corroborated,

    Mixed
}

public static class EvidenceGrading
{
    public const int MinimumEpisodesForLone = 3;

    /// <param name="stored">This episode's stored code.</param>
    /// <param name="detected">This episode's detected code.</param>
    /// <param name="peers">Every episode of the podcast as (stored code, detected code, flagged as a disagreement).</param>
    public static PodcastAgreement Agreement(string stored, string detected, IReadOnlyCollection<(string Stored, string? Detected, bool Flagged)> peers)
    {
        var sameStored = peers.Where(p => p.Stored == stored).ToArray();
        var flaggedSame = sameStored.Count(p => p.Flagged && string.Equals(p.Detected, detected, StringComparison.Ordinal));
        if (sameStored.Length < MinimumEpisodesForLone)
        {
            return flaggedSame >= 2 && flaggedSame * 2 >= sameStored.Length ? PodcastAgreement.Corroborated : PodcastAgreement.NotApplicable;
        }

        if (flaggedSame == 1)
        {
            return PodcastAgreement.Lone;
        }

        return flaggedSame >= 2 && flaggedSame * 2 >= sameStored.Length ? PodcastAgreement.Corroborated : PodcastAgreement.Mixed;
    }

    /// <summary>A lone flag drops one tier; a corroborated Moderate flag rises to Strong. Weak never rises.</summary>
    public static LanguageEvidenceStrength Final(LanguageEvidenceStrength wordStrength, PodcastAgreement agreement) =>
        agreement switch
        {
            PodcastAgreement.Lone => wordStrength == LanguageEvidenceStrength.Strong ? LanguageEvidenceStrength.Moderate : LanguageEvidenceStrength.Weak,
            PodcastAgreement.Corroborated when wordStrength == LanguageEvidenceStrength.Moderate => LanguageEvidenceStrength.Strong,
            _ => wordStrength
        };
}
