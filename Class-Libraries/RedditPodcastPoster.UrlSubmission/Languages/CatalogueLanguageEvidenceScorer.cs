namespace RedditPodcastPoster.UrlSubmission.Languages;

public enum LanguageEvidenceStrength
{
    Weak,
    Moderate,
    Strong
}

/// <summary>How well a detected language is supported by the text (#1972). Display and triage only; it never changes what <see cref="ICatalogueLanguageDetector"/> returns.</summary>
/// <param name="Score">Weighted sum over distinct matched function words; 0 when the basis is not word-based.</param>
/// <param name="WeightedWords">Distinct matched words that carry any weight.</param>
/// <param name="TitleMatch">A weighted word matched in a title field.</param>
/// <param name="WordBased">False when the language has no function-word list (script detections, unlisted languages): then there is nothing to score and the strength is Strong.</param>
public sealed record CatalogueLanguageEvidence(
    double Score,
    int WeightedWords,
    bool TitleMatch,
    bool WordBased,
    LanguageEvidenceStrength Strength)
{
    public string Describe() => WordBased
        ? $"evidence {Strength.ToString().ToLowerInvariant()} (score {Score:0.#}, {WeightedWords} words{(TitleMatch ? ", title match" : string.Empty)})"
        : "evidence strong (script or unlisted language)";
}

/// <summary>
/// Grades a detected language by the function words that support it. Rules: a word of 1 or 2 letters carries no weight;
/// a short word that is a common English or URL token (com, do, as, ...) carries none; a word that appears in more than
/// one language's list carries half; a word of 5 or more letters earns an extra half; a weighted word in a title adds one.
/// </summary>
public static class CatalogueLanguageEvidenceScorer
{
    public const double StrongScore = 4;
    public const double ModerateScore = 2;

    /// <summary>Spelled like a function word of another language but common in English text, URLs and names.</summary>
    internal static readonly HashSet<string> AmbiguousWords = new(StringComparer.Ordinal)
    {
        "com", "do", "as", "die", "van", "kung", "mint"
    };

    public static CatalogueLanguageEvidence Score(CatalogueLanguageTexts texts, string? code)
    {
        ArgumentNullException.ThrowIfNull(texts);
        if (string.IsNullOrWhiteSpace(code) || !CatalogueLanguageDetector.LatinWords.TryGetValue(code, out var list))
        {
            return new CatalogueLanguageEvidence(0, 0, false, false, LanguageEvidenceStrength.Strong);
        }

        var matched = new HashSet<string>(StringComparer.Ordinal);
        var titleMatched = new HashSet<string>(StringComparer.Ordinal);
        foreach (var field in texts.Fields)
        {
            if (string.IsNullOrWhiteSpace(field.Text))
            {
                continue;
            }

            foreach (var token in CatalogueLanguageDetector.Tokens(field.Text))
            {
                if (!list.Contains(token) || Weight(token) <= 0)
                {
                    continue;
                }

                matched.Add(token);
                if (field.Key.EndsWith("Title", StringComparison.Ordinal))
                {
                    titleMatched.Add(token);
                }
            }
        }

        var score = matched.Sum(word => Weight(word)) + (titleMatched.Count > 0 ? 1 : 0);
        var strength = matched.Count >= 2 && score >= StrongScore ? LanguageEvidenceStrength.Strong
            : matched.Count >= 2 && score >= ModerateScore ? LanguageEvidenceStrength.Moderate
            : LanguageEvidenceStrength.Weak;
        return new CatalogueLanguageEvidence(score, matched.Count, titleMatched.Count > 0, true, strength);
    }

    private static double Weight(string word)
    {
        if (word.Length <= 2 || AmbiguousWords.Contains(word))
        {
            return 0;
        }

        var weight = CatalogueLanguageDetector.LatinWords.Count(pair => pair.Value.Contains(word)) > 1 ? 0.5 : 1;
        return word.Length >= 5 ? weight + 0.5 : weight;
    }
}
