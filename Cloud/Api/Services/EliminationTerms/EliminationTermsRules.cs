using RedditPodcastPoster.Persistence.Abstractions.Repositories;

namespace Api.Services.EliminationTerms;

/// <summary>
/// Pure rules for the curator-managed elimination terms (#1975). <c>PodcastFilter</c> matches
/// <c>title/description.ToLower().Contains(term)</c> with the stored term as-is, so a term only ever matches when it is
/// stored lower-cased: every write therefore stores lower-cased, trimmed, de-duplicated terms (and re-normalises any
/// legacy mixed-case entries that were already in the list).
/// </summary>
public static class EliminationTermsRules
{
    /// <summary>Safety default (a 1-2 letter term would remove most episodes); enforced on add only. Jon can change it.</summary>
    public const int MinTermLength = 3;

    public const int MaxTermLength = 100;
    public const int MaxTerms = 500;

    /// <summary>Removal only needs a non-empty term, so legacy short or odd terms can still be removed.</summary>
    public static string? ValidateForRemove(string? term) =>
        string.IsNullOrWhiteSpace(term) ? "Term is required." : null;

    public static string? ValidateForAdd(string? term)
    {
        var trimmed = term?.Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            return "Term is required.";
        }

        if (trimmed.Length < MinTermLength)
        {
            return $"Term must be at least {MinTermLength} characters.";
        }

        if (trimmed is "." or "..")
        {
            return "Term must not be . or .. .";
        }

        if (trimmed.Length > MaxTermLength)
        {
            return $"Term must be at most {MaxTermLength} characters.";
        }

        if (trimmed.Any(c => c is '/' or '\\' || char.IsControl(c)))
        {
            return "Term must not contain '/', '\\' or control characters.";
        }

        return null;
    }

    public static string Normalise(string term) => term.Trim().ToLowerInvariant();

    /// <summary>
    /// Lower-cased, case-insensitively distinct, ordinal-sorted. Stored entries keep their spaces: the filter matches
    /// the stored string, so trimming a padded term would turn a whole-word match into a bare substring.
    /// </summary>
    public static IReadOnlyList<string> NormaliseList(IEnumerable<string> terms) =>
        terms
            .Where(t => !string.IsNullOrWhiteSpace(t))
            .Select(t => t.ToLowerInvariant())
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToList();

    public static EliminationTermsChange Add(IReadOnlyList<string> stored, string term)
    {
        var next = NormaliseList(stored.Append(Normalise(term)));
        if (next.Count > MaxTerms && next.Count > NormaliseList(stored).Count)
        {
            return EliminationTermsChange.Reject($"At most {MaxTerms} elimination terms are allowed.");
        }

        return stored.SequenceEqual(next, StringComparer.Ordinal)
            ? EliminationTermsChange.Unchanged
            : EliminationTermsChange.Replace(next);
    }

    public static EliminationTermsChange Remove(IReadOnlyList<string> stored, string term)
    {
        var normalised = Normalise(term);
        // The term exactly as listed goes first; only when none is, a padded entry that reads the same is removed.
        var exact = term.ToLowerInvariant();
        var hasExact = stored.Any(t => t.ToLowerInvariant().Equals(exact, StringComparison.Ordinal));
        var next = NormaliseList(stored.Where(t => hasExact
            ? !t.ToLowerInvariant().Equals(exact, StringComparison.Ordinal)
            : !Normalise(t).Equals(normalised, StringComparison.Ordinal)));
        return stored.SequenceEqual(next, StringComparer.Ordinal)
            ? EliminationTermsChange.Unchanged
            : EliminationTermsChange.Replace(next);
    }
}
