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
    public const int MaxTermLength = 100;
    public const int MaxTerms = 500;

    public static string? Validate(string? term)
    {
        var trimmed = term?.Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            return "Term is required.";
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

    /// <summary>Lower-cased, trimmed, case-insensitively distinct, ordinal-sorted.</summary>
    public static IReadOnlyList<string> NormaliseList(IEnumerable<string> terms) =>
        terms
            .Where(t => !string.IsNullOrWhiteSpace(t))
            .Select(Normalise)
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToList();

    public static EliminationTermsChange Add(IReadOnlyList<string> stored, string term)
    {
        var next = NormaliseList(stored.Append(term));
        if (next.Count > MaxTerms)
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
        var next = NormaliseList(stored.Where(t => !Normalise(t).Equals(normalised, StringComparison.Ordinal)));
        return stored.SequenceEqual(next, StringComparer.Ordinal)
            ? EliminationTermsChange.Unchanged
            : EliminationTermsChange.Replace(next);
    }
}
