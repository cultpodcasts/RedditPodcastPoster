using System.Text.Json.Serialization;

namespace Api.Dtos;

public class DiscoverySubmitRequest
{
    [JsonPropertyName("ids")]
    public Guid[] DiscoveryResultsDocumentIds { get; set; } = [];

    [JsonPropertyName("resultIds")]
    public Guid[] ResultIds { get; set; } = [];

    /// <summary>
    /// Answers for items whose detected language is not supported yet. Keys are discovery result ids;
    /// values are <c>add</c> or <c>continue</c>. Omitted ids have not been answered. Cancelled ids are left out of
    /// <see cref="ResultIds"/>.
    /// </summary>
    [JsonPropertyName("languageDecisions")]
    public Dictionary<Guid, string>? LanguageDecisions { get; set; }

    /// <summary>
    /// Answers for items whose authority search matched several programmes. Keys are discovery result ids;
    /// values are <c>select</c> or <c>continue</c>. With <c>select</c>, also send <see cref="SelectedIdentityKeys"/>.
    /// </summary>
    [JsonPropertyName("identityDecisions")]
    public Dictionary<Guid, string>? IdentityDecisions { get; set; }

    [JsonPropertyName("selectedIdentityKeys")]
    public Dictionary<Guid, string>? SelectedIdentityKeys { get; set; }

    /// <summary>
    /// Answers for items that look like a film, TV show or news report. Keys are discovery result ids;
    /// values are <c>select</c> or <c>continue</c> (keep as a podcast). With <c>select</c>, also send
    /// <see cref="SelectedKindKeys"/>.
    /// </summary>
    [JsonPropertyName("kindDecisions")]
    public Dictionary<Guid, string>? KindDecisions { get; set; }

    [JsonPropertyName("selectedKindKeys")]
    public Dictionary<Guid, string>? SelectedKindKeys { get; set; }

    /// <summary>
    /// Advisory subject suggestions per result (#1995). Used only by a <c>curate:supervised</c> submit; stored on the held
    /// submission and shown to the supervisor, never applied to subjects or the subject matcher.
    /// </summary>
    [JsonPropertyName("subjectSuggestions")]
    public DiscoverySubjectSuggestionRequest[]? SubjectSuggestions { get; set; }

    /// <summary>Supervised submits only, as are <see cref="SubmitterItems"/> and <see cref="IdempotencyKey"/>.</summary>
    [JsonPropertyName("submissionNote")]
    public string? SubmissionNote { get; set; }

    [JsonPropertyName("submitterItems")]
    public DiscoverySubmitterItemRequest?[]? SubmitterItems { get; set; }

    /// <summary>A repeat from the same submitter returns the submission already made.</summary>
    [JsonPropertyName("idempotencyKey")]
    public string? IdempotencyKey { get; set; }
}
