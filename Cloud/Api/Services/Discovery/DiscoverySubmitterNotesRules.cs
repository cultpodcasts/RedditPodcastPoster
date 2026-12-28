using DiscoverySubmitterItemRequest = Api.Dtos.DiscoverySubmitterItemRequest;
using Api.Models;
using RedditPodcastPoster.Models.Discovery;

namespace Api.Services.Discovery;

/// <summary>
/// Limits and storage shape of the submitter's notes (#2215). Only a held (supervised) submit keeps them, so only
/// one may send them.
/// </summary>
public static class DiscoverySubmitterNotesRules
{
    public const int MaxItems = 100;
    public const int MaxSubmissionNoteLength = 2000;
    public const int MaxNoteLength = 1000;
    public const int MaxLanguageCodeLength = 20;
    public const int MaxLanguageNoteLength = 300;
    public const int MaxNonCanonicalSubjects = 10;
    public const int MaxNonCanonicalSubjectLength = 120;
    public const int MaxSearchTerms = 20;
    public const int MaxSearchTermLength = 100;
    public const int MaxFlaggedSubjects = 10;
    public const int MaxFlaggedSubjectLength = 200;
    public const int MaxFlaggedReasonLength = 200;
    public const int MaxIdempotencyKeyLength = 100;

    private static readonly string[] Confidences = ["keep", "borderline"];

    /// <summary>True when the request uses anything only a supervised submit may send.</summary>
    public static bool Present(DiscoverySubmitRequest request) =>
        request.SubmissionNote is not null || request.SubmitterItems is not null || request.IdempotencyKey is not null;

    public static IReadOnlyList<string> Validate(DiscoverySubmitRequest request, ISet<Guid> knownResultIds)
    {
        var errors = new List<string>();
        Limit(errors, "submissionNote", request.SubmissionNote, MaxSubmissionNoteLength);
        Limit(errors, "idempotencyKey", request.IdempotencyKey, MaxIdempotencyKeyLength);
        var items = request.SubmitterItems ?? [];
        if (items.Count > MaxItems)
        {
            errors.Add($"At most {MaxItems} submitterItems are allowed per submission.");
        }

        var seen = new HashSet<Guid>();
        for (var i = 0; i < items.Count; i++)
        {
            var at = $"submitterItems[{i}]";
            if (items[i] is not { } item)
            {
                errors.Add($"{at}: entry is required.");
                continue;
            }

            if (!knownResultIds.Contains(item.ResultId))
            {
                errors.Add($"{at}: resultId is not in the submitted reports.");
            }
            else if (!seen.Add(item.ResultId))
            {
                errors.Add($"{at}: resultId is listed more than once.");
            }

            if (Text(item.Confidence) is { } confidence &&
                !Confidences.Contains(confidence, StringComparer.OrdinalIgnoreCase))
            {
                errors.Add($"{at}: confidence must be keep or borderline.");
            }

            Limit(errors, $"{at}.note", item.Note, MaxNoteLength);
            Limit(errors, $"{at}.languageCode", item.LanguageCode, MaxLanguageCodeLength);
            Limit(errors, $"{at}.languageNote", item.LanguageNote, MaxLanguageNoteLength);
            List(errors, $"{at}.nonCanonicalSubjects", item.NonCanonicalSubjects, MaxNonCanonicalSubjects,
                MaxNonCanonicalSubjectLength);
            List(errors, $"{at}.suggestedSearchTerms", item.SuggestedSearchTerms, MaxSearchTerms, MaxSearchTermLength);

            var flagged = item.FlaggedWrongSubjects ?? [];
            if (flagged.Length > MaxFlaggedSubjects)
            {
                errors.Add($"{at}.flaggedWrongSubjects: at most {MaxFlaggedSubjects} are allowed.");
            }

            for (var j = 0; j < flagged.Length; j++)
            {
                var entry = $"{at}.flaggedWrongSubjects[{j}]";
                if (Text(flagged[j]?.Subject) is null)
                {
                    errors.Add($"{entry}: subject is required.");
                    continue;
                }

                Limit(errors, $"{entry}.subject", flagged[j]!.Subject, MaxFlaggedSubjectLength);
                Limit(errors, $"{entry}.reason", flagged[j]!.Reason, MaxFlaggedReasonLength);
            }
        }

        return errors;
    }

    public static string? Text(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    public static DiscoverySubmitterItem[]? ToStored(IReadOnlyList<DiscoverySubmitterItemRequest?>? items) =>
        items is not { Count: > 0 }
            ? null
            : items.Select(item => new DiscoverySubmitterItem
            {
                ResultId = item!.ResultId,
                Confidence = Text(item.Confidence)?.ToLowerInvariant(),
                Note = Text(item.Note),
                LanguageCode = Text(item.LanguageCode),
                LanguageNote = Text(item.LanguageNote),
                NonCanonicalSubjects = Terms(item.NonCanonicalSubjects),
                SuggestedSearchTerms = Terms(item.SuggestedSearchTerms),
                FlaggedWrongSubjects = item.FlaggedWrongSubjects is not { Length: > 0 } flagged
                    ? null
                    : flagged.Select(x => new DiscoveryFlaggedSubject
                        { Subject = x!.Subject!.Trim(), Reason = Text(x.Reason) }).ToArray()
            }).ToArray();

    private static string[]? Terms(string?[]? values) =>
        values is not { Length: > 0 }
            ? null
            : values.Select(x => x!.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

    private static void Limit(List<string> errors, string name, string? value, int max)
    {
        if (Text(value) is { } text && text.Length > max)
        {
            errors.Add($"{name} is limited to {max} characters.");
        }
    }

    private static void List(List<string> errors, string name, string?[]? values, int maxCount, int maxLength)
    {
        if (values is null)
        {
            return;
        }

        if (values.Length > maxCount)
        {
            errors.Add($"{name}: at most {maxCount} are allowed.");
        }

        if (values.Any(x => string.IsNullOrWhiteSpace(x)))
        {
            errors.Add($"{name}: must not contain blank entries.");
        }
        else if (values.Any(x => x!.Trim().Length > maxLength))
        {
            errors.Add($"{name}: each is limited to {maxLength} characters.");
        }
    }
}
