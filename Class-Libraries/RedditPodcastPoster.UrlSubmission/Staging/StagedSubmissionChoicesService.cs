using RedditPodcastPoster.Models.Episodes;
using RedditPodcastPoster.Models.StagedSubmissions;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using RedditPodcastPoster.UrlSubmission.Languages;

namespace RedditPodcastPoster.UrlSubmission.Staging;

public enum SetChoicesOutcome
{
    Saved = 0,
    NotFound,
    NotPermitted,
    NotEditable,
    Invalid,
    Conflict
}

public sealed record SetChoicesResult(SetChoicesOutcome Outcome, string? Message = null);

public interface IStagedSubmissionChoicesService
{
    /// <summary>Replaces the curator's choices on a staged item; empty choices clear them (#2253).</summary>
    Task<SetChoicesResult> Set(
        Guid id,
        string etag,
        StagedSubmissionChoices choices,
        StagedSubmissionActor actor,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// Saves choices for whoever may create the episode: a curator, and on a supervised submitter's item only one of their
/// supervisors or an admin.
/// </summary>
public sealed class StagedSubmissionChoicesService(
    IStagedSubmissionRepository repository,
    ILookupRepository lookupRepository) : IStagedSubmissionChoicesService
{
    public async Task<SetChoicesResult> Set(
        Guid id,
        string etag,
        StagedSubmissionChoices choices,
        StagedSubmissionActor actor,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(choices);
        ArgumentNullException.ThrowIfNull(actor);
        var current = await repository.GetById(id, cancellationToken);
        if (current is null || string.IsNullOrWhiteSpace(actor.Subject))
        {
            return new SetChoicesResult(SetChoicesOutcome.NotFound);
        }

        var supervised = current.SupervisorCreates == true || current.Submitter.Supervised;
        var permitted = actor.IsCurator &&
                        (!supervised || (actor.IsSupervisor &&
                                         StagedSubmissionCommitter.IsSupervisorAllowed(current, actor.Subject,
                                             actor.IsAdmin)));
        if (!permitted)
        {
            // Another submitter's item is invisible to a non-curator, as on GET.
            var visible = actor.IsCurator ||
                          string.Equals(current.Submitter.Subject, actor.Subject, StringComparison.Ordinal);
            return new SetChoicesResult(visible ? SetChoicesOutcome.NotPermitted : SetChoicesOutcome.NotFound);
        }

        if (current.State is not (StagedSubmissionState.Staged or StagedSubmissionState.AwaitingSupervisorReview))
        {
            return new SetChoicesResult(SetChoicesOutcome.NotEditable);
        }

        if (current.ETag is null || !string.Equals(current.ETag, etag, StringComparison.Ordinal))
        {
            return new SetChoicesResult(SetChoicesOutcome.Conflict);
        }

        var cleaned = new StagedSubmissionChoices
        {
            KeepAsPodcast = choices.KeepAsPodcast,
            AddSubjects = Clean(choices.AddSubjects),
            RemoveSubjects = Clean(choices.RemoveSubjects),
            SearchTerms = Clean(choices.SearchTerms?.SelectMany(x => (x ?? string.Empty).Split(',')))
        };
        if (cleaned.AddSubjects.Intersect(cleaned.RemoveSubjects, StringComparer.OrdinalIgnoreCase).Any())
        {
            return new SetChoicesResult(SetChoicesOutcome.Invalid, "A subject cannot be both added and removed.");
        }

        if (!string.IsNullOrWhiteSpace(choices.Language))
        {
            var language = choices.Language.Trim();
            if (EpisodeLanguageResolution.IsEnglish(language))
            {
                cleaned.Language = "en";
            }
            else
            {
                var supported = await SupportedLanguageCodeSource.Load(lookupRepository);
                cleaned.Language = supported.FirstOrDefault(x => string.Equals(x, language, StringComparison.OrdinalIgnoreCase));
                if (cleaned.Language is null)
                {
                    return new SetChoicesResult(SetChoicesOutcome.Invalid, "The language is not supported.");
                }
            }
        }

        current.Choices = cleaned.IsEmpty ? null : cleaned;
        var saved = await repository.TryReplace(current, current.ETag, cancellationToken);
        return new SetChoicesResult(saved is null ? SetChoicesOutcome.Conflict : SetChoicesOutcome.Saved);
    }

    private static string[] Clean(IEnumerable<string?>? values) =>
        (values ?? [])
        .Where(x => !string.IsNullOrWhiteSpace(x))
        .Select(x => x!.Trim())
        .Distinct(StringComparer.OrdinalIgnoreCase)
        .ToArray();
}
