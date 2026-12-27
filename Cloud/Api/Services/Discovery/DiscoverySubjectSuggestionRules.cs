using Api.Models;
using RedditPodcastPoster.Models.Discovery;

namespace Api.Services.Discovery;

/// <summary>
/// The one validator for advisory subject suggestions (#1995). Suggestions never change a result's subjects or the
/// subject matcher; they are stored and shown only.
/// </summary>
public static class DiscoverySubjectSuggestionRules
{
    public const int MaxSuggestionsPerSubmission = 100;
    public const int MaxSuggestionsPerResult = 10;
    public const int MaxSubjectLength = 200;
    public const int MaxReasonLength = 1000;
    public const int MaxMatchedTerms = 20;
    public const int MaxMatchedTermLength = 200;

    /// <summary>Returns the validation errors (empty when valid).</summary>
    public static IReadOnlyList<string> Validate(
        IReadOnlyList<DiscoverySubjectSuggestionInput>? suggestions, ISet<Guid> knownResultIds)
    {
        var errors = new List<string>();
        if (suggestions is not { Count: > 0 })
        {
            return errors;
        }

        if (suggestions.Count > MaxSuggestionsPerSubmission)
        {
            errors.Add($"At most {MaxSuggestionsPerSubmission} subject suggestions are allowed per submission.");
        }

        for (var i = 0; i < suggestions.Count; i++)
        {
            var s = suggestions[i];
            var at = $"subjectSuggestions[{i}]";
            if (s is null)
            {
                errors.Add($"{at}: entry is required.");
                continue;
            }

            if (!knownResultIds.Contains(s.ResultId))
            {
                errors.Add($"{at}: resultId is not in the submitted reports.");
            }

            if (string.IsNullOrWhiteSpace(s.Subject))
            {
                errors.Add($"{at}: subject is required.");
            }
            else if (s.Subject.Trim().Length > MaxSubjectLength)
            {
                errors.Add($"{at}: subject is limited to {MaxSubjectLength} characters.");
            }

            if (string.IsNullOrWhiteSpace(s.Reason))
            {
                errors.Add($"{at}: reason is required.");
            }
            else if (s.Reason.Trim().Length > MaxReasonLength)
            {
                errors.Add($"{at}: reason is limited to {MaxReasonLength} characters.");
            }

            if (s.MatchedTerms == null)
            {
                errors.Add($"{at}: matchedTerms is required (use [] when there are none).");
            }
            else
            {
                if (s.MatchedTerms.Count > MaxMatchedTerms)
                {
                    errors.Add($"{at}: at most {MaxMatchedTerms} matchedTerms are allowed.");
                }

                if (s.MatchedTerms.Any(t => string.IsNullOrWhiteSpace(t)))
                {
                    errors.Add($"{at}: matchedTerms must not contain blank terms.");
                }
                else if (s.MatchedTerms.Any(t => t!.Trim().Length > MaxMatchedTermLength))
                {
                    errors.Add($"{at}: each matched term is limited to {MaxMatchedTermLength} characters.");
                }
            }
        }

        foreach (var group in suggestions.Where(s => s is not null).GroupBy(s => s.ResultId))
        {
            if (group.Count() > MaxSuggestionsPerResult)
            {
                errors.Add($"Result '{group.Key}': at most {MaxSuggestionsPerResult} subject suggestions are allowed.");
            }

            var duplicate = group.Where(s => !string.IsNullOrWhiteSpace(s.Subject))
                .GroupBy(s => s.Subject!.Trim(), StringComparer.OrdinalIgnoreCase)
                .FirstOrDefault(g => g.Count() > 1);
            if (duplicate != null)
            {
                errors.Add($"Result '{group.Key}': subject '{duplicate.Key}' is suggested more than once.");
            }
        }

        return errors;
    }

    /// <summary>Trims and assigns ids. Call only after <see cref="Validate"/> returned no errors.</summary>
    public static DiscoverySubjectSuggestion[]? ToStored(IReadOnlyList<DiscoverySubjectSuggestionInput>? suggestions) =>
        suggestions is not { Count: > 0 }
            ? null
            : suggestions.Select(s => new DiscoverySubjectSuggestion
            {
                Id = Guid.NewGuid(),
                ResultId = s.ResultId,
                Subject = s.Subject!.Trim(),
                Reason = s.Reason!.Trim(),
                MatchedTerms = s.MatchedTerms!.Select(t => t!.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToArray()
            }).ToArray();
}
