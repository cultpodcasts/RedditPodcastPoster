using System.Text;
using System.Text.RegularExpressions;

namespace RedditPodcastPoster.Subjects.Matching;

/// <summary>
/// Counts a subject term in a title or description (#2123). A term is matched as a whole word. Japanese, Chinese,
/// Thai, Lao, Khmer and Burmese put no spaces between words, so there is no word boundary to require: a term edge in
/// one of those scripts matches anywhere, and a Latin edge next to such text only has to avoid running into another
/// letter or digit of a spaced script. Full-width and half-width forms are folded first. Text with none of this is
/// matched exactly as before.
/// </summary>
public static partial class SubjectTermCounter
{
    // Han (supplementary-plane Han by its high surrogate, so emoji do not count), kana, Thai, Lao, Burmese, Khmer.
    private const string Unspaced =
        @"\u3005-\u3007\u3040-\u30FF\u31F0-\u31FF\u3400-\u4DBF\u4E00-\u9FFF\uF900-\uFAFF\uFF66-\uFF9F" +
        @"\u0E00-\u0EFF\u1000-\u109F\u1780-\u17FF\uD840-\uD8BF";

    // Or full-width Latin letters and digits, which need folding.
    [GeneratedRegex("[" + Unspaced + @"\uFF10-\uFF19\uFF21-\uFF3A\uFF41-\uFF5A]")]
    private static partial Regex NeedsScriptAwareness();

    [GeneratedRegex("^[" + Unspaced + "]")]
    private static partial Regex StartsUnspaced();

    [GeneratedRegex("[" + Unspaced + @"]$|[\uD840-\uD8BF][\uDC00-\uDFFF]$")]
    private static partial Regex EndsUnspaced();

    [GeneratedRegex(@"[\uFF01-\uFF9F]+")]
    private static partial Regex WidthForms();

    public static int Count(string term, string sentence)
    {
        if (!NeedsScriptAwareness().IsMatch(term) && !NeedsScriptAwareness().IsMatch(sentence))
        {
            return Regex.Matches(sentence, @"\b" + Regex.Escape(term) + @"\b", RegexOptions.IgnoreCase).Count;
        }

        term = Fold(term);
        sentence = Fold(sentence);
        const string spacedWordCharacter = @"[\w-[" + Unspaced + "]]";
        var before = StartsUnspaced().IsMatch(term) || !Regex.IsMatch(term, @"^\w")
            ? string.Empty
            : $"(?<!{spacedWordCharacter})";
        var after = EndsUnspaced().IsMatch(term) || !Regex.IsMatch(term, @"\w$")
            ? string.Empty
            : $"(?!{spacedWordCharacter})";
        return Regex.Matches(sentence, before + Regex.Escape(term) + after, RegexOptions.IgnoreCase).Count;
    }

    // Only the full-width and half-width forms: folding the whole text would also turn symbols such as the trade
    // mark into letters. Runs keep a half-width voiced mark together with its letter.
    private static string Fold(string value) =>
        WidthForms().Replace(value, run => run.Value.Normalize(NormalizationForm.FormKC));
}
