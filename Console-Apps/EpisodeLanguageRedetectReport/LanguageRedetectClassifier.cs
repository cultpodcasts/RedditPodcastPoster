using RedditPodcastPoster.Models.Podcasts;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using RedditPodcastPoster.UrlSubmission.Languages;

namespace EpisodeLanguageRedetectReport;

public sealed record LanguageRow(
    Guid Id, string Title, string Description, string? Stored, string? Detected, LanguageVerdict Verdict, string Evidence)
{
    public string Grade { get; init; } = string.Empty;
}

public sealed class LanguagePodcastResult(Podcast podcast)
{
    public Podcast Podcast { get; } = podcast;
    public List<LanguageRow> Rows { get; } = [];
    public bool Truncated { get; set; }
}

/// <summary>
/// Reads a podcast's not-removed episodes and grades each one (#1957), shared by the report and the slice B apply
/// (#1966) so both select exactly the same rows. It only reads.
/// </summary>
public class LanguageRedetectClassifier(IEpisodeRepository episodeRepository, ICatalogueLanguageDetector detector)
{
    public async Task<LanguagePodcastResult> Read(
        Podcast podcast, int maxEpisodes, IReadOnlySet<string> unreviewed, CancellationToken cancellationToken)
    {
        var result = new LanguagePodcastResult(podcast);
        var evidence = new List<CatalogueLanguageEvidence?>();
        await foreach (var episode in episodeRepository.GetByPodcastId(
                           podcast.Id,
                           x => !x.Removed,
                           x => new EpisodeLanguageRow
                           {
                               Id = x.Id, Title = x.Title, Description = x.Description, Language = x.Language
                           }).WithCancellation(cancellationToken))
        {
            if (result.Rows.Count >= maxEpisodes)
            {
                // Stop reading: no further page is fetched, so the read volume stays bounded.
                result.Truncated = true;
                break;
            }

            // Episode text only: the parent's name and description would drag every episode toward the parent's language.
            var detection = detector.Detect(CatalogueLanguageTexts.From(null, null, episode.Title, episode.Description, "Podcast", "Episode"));
            var verdict = LanguageComparison.Compare(episode.Language, detection.Code, unreviewed);
            var matched = string.Join("; ", detection.Signals.Select(s => $"{s.Label}: {s.Reason}"));
            result.Rows.Add(new LanguageRow(
                episode.Id, episode.Title, episode.Description, episode.Language, detection.Code, verdict, matched));
            var texts = CatalogueLanguageTexts.From(null, null, episode.Title, episode.Description, "Podcast", "Episode");
            evidence.Add(detection.Code is null ? null : CatalogueLanguageEvidenceScorer.Score(texts, detection.Code));
        }

        GradeDisagreements(result, evidence);
        return result;
    }

    /// <summary>
    /// Scores each disagreement (#1972): word evidence, then podcast agreement. A reviewed-language disagreement whose final
    /// strength is Weak becomes <see cref="LanguageVerdict.DisagreeWeak"/>; unreviewed stays unreviewed. Nothing is written.
    /// </summary>
    private static void GradeDisagreements(LanguagePodcastResult result, IReadOnlyList<CatalogueLanguageEvidence?> evidence)
    {
        var peers = result.Rows
            .Select(r => (Stored: LanguageComparison.StoredCode(r.Stored), r.Detected,
                Flagged: r.Verdict is LanguageVerdict.Disagree or LanguageVerdict.DisagreeUnreviewed))
            .ToArray();
        for (var i = 0; i < result.Rows.Count; i++)
        {
            var row = result.Rows[i];
            if (row.Verdict is not (LanguageVerdict.Disagree or LanguageVerdict.DisagreeUnreviewed) || evidence[i] is not { } e)
            {
                continue;
            }

            var agreement = EvidenceGrading.Agreement(LanguageComparison.StoredCode(row.Stored), row.Detected!, peers);
            var final = EvidenceGrading.Final(e.Strength, agreement);
            var verdict = row.Verdict == LanguageVerdict.Disagree && final == LanguageEvidenceStrength.Weak
                ? LanguageVerdict.DisagreeWeak
                : row.Verdict;
            result.Rows[i] = row with
            {
                Verdict = verdict,
                Grade = $"{e.Describe()}; podcast agreement {agreement.ToString().ToLowerInvariant()}; final {final.ToString().ToLowerInvariant()}"
            };
        }
    }
}
