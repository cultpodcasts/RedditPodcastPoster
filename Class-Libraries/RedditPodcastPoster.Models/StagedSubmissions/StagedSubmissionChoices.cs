using System.Text.Json.Serialization;
using RedditPodcastPoster.Models.Catalogue;
using RedditPodcastPoster.Models.Episodes;

namespace RedditPodcastPoster.Models.StagedSubmissions;

/// <summary>
/// What the curator chose for the episode while working on a staged item (#2253 slice 2). Saved on the item and applied
/// when the episode is created. Kept apart from <see cref="StagedSubmissionDecision"/>, which a commit body replaces.
/// </summary>
public sealed class StagedSubmissionChoices
{
    [JsonPropertyName("keepAsPodcast")]
    [JsonPropertyOrder(10)]
    public bool KeepAsPodcast { get; set; }

    [JsonPropertyName("addSubjects")]
    [JsonPropertyOrder(20)]
    public string[] AddSubjects { get; set; } = [];

    [JsonPropertyName("removeSubjects")]
    [JsonPropertyOrder(30)]
    public string[] RemoveSubjects { get; set; } = [];

    /// <summary>Single terms, added to the episode's comma-separated search terms.</summary>
    [JsonPropertyName("searchTerms")]
    [JsonPropertyOrder(40)]
    public string[] SearchTerms { get; set; } = [];

    /// <summary><c>null</c> keeps the language the episode is created with; <c>en</c> makes it English.</summary>
    [JsonPropertyName("language")]
    [JsonPropertyOrder(50)]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Language { get; set; }

    [JsonIgnore]
    public bool IsEmpty =>
        !KeepAsPodcast && AddSubjects.Length == 0 && RemoveSubjects.Length == 0 && SearchTerms.Length == 0 &&
        Language is null;

    /// <summary>Applies the choices to the episode being created, on top of what was matched for it.</summary>
    public void ApplyTo(Episode episode)
    {
        ArgumentNullException.ThrowIfNull(episode);
        if (KeepAsPodcast)
        {
            episode.KeepAsPodcast = true;
        }

        if (AddSubjects.Length > 0 || RemoveSubjects.Length > 0)
        {
            var subjects = episode.Subjects
                .Where(x => !RemoveSubjects.Contains(x, StringComparer.OrdinalIgnoreCase))
                .Union(AddSubjects, StringComparer.OrdinalIgnoreCase)
                .ToList();
            episode.ApplyUserSubjects(subjects);
            // A removed subject that was not matched yet is remembered too, so later enrichment does not add it.
            episode.RemovedSubjects.AddRange(
                RemoveSubjects.Except(episode.RemovedSubjects, StringComparer.OrdinalIgnoreCase).ToArray());
            episode.RemovedSubjects.RemoveAll(x => AddSubjects.Contains(x, StringComparer.OrdinalIgnoreCase));
        }

        if (SearchTerms.Length > 0)
        {
            var terms = (episode.SearchTerms ?? string.Empty)
                .Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
                .Union(SearchTerms, StringComparer.OrdinalIgnoreCase);
            episode.SearchTerms = SearchTermsCsv.Trim(string.Join(',', terms));
        }

        if (Language != null)
        {
            episode.Language = EpisodeLanguageResolution.ToStoredLanguage(Language);
        }
    }
}
