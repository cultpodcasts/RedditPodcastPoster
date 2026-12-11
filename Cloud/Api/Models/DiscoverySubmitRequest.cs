using RedditPodcastPoster.Models.StagedSubmissions;
namespace Api.Models;

public class DiscoverySubmitRequest
{
    public Guid[] DiscoveryResultsDocumentIds { get; set; } = [];

    public Guid[] ResultIds { get; set; } = [];

    /// <summary>Discovery result id to <c>add</c> or <c>continue</c> after an unsupported-language prompt.</summary>
    public Dictionary<Guid, string>? LanguageDecisions { get; set; }

    /// <summary>Discovery result id to <c>select</c> or <c>continue</c> after an ambiguous-identity prompt.</summary>
    public Dictionary<Guid, string>? IdentityDecisions { get; set; }

    /// <summary>Discovery result id to candidate key when <see cref="IdentityDecisions"/> is <c>select</c>.</summary>
    public Dictionary<Guid, string>? SelectedIdentityKeys { get; set; }

    /// <summary>Discovery result id to <c>select</c> or <c>continue</c> after a kind-suggestion prompt.</summary>
    public Dictionary<Guid, string>? KindDecisions { get; set; }

    /// <summary>Discovery result id to candidate key when <see cref="KindDecisions"/> is <c>select</c>.</summary>
    public Dictionary<Guid, string>? SelectedKindKeys { get; set; }

    /// <summary>
    /// Who the staged documents are attributed to when <c>submitStaging</c> is on (S9, #1686): the curating caller, or
    /// for a supervisor apply the supervised curator who submitted. Set by the host, never by the client. Null:
    /// nothing can be staged for this request.
    /// </summary>
    public StagedSubmissionSubmitter? StagingSubmitter { get; set; }
}
