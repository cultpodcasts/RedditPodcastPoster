using System.Diagnostics.CodeAnalysis;
using RedditPodcastPoster.Models.Catalogue;
using RedditPodcastPoster.Models.StagedSubmissions;
using RedditPodcastPoster.PodcastServices.Abstractions.Models;
using RedditPodcastPoster.UrlSubmission.Models;

namespace Api.Models;

public class SubmitUrlRequest
{
    public required Uri Url { get; set; }

    public Guid? PodcastId { get; set; }

    public string? PodcastName { get; set; }

    /// <summary><c>NewsOrganisation</c>, <c>TvShow</c> or <c>NewsShow</c>, case-insensitive (website hub Submit URL).</summary>
    public string? ParentKind { get; set; }

    public Guid? ParentId { get; set; }

    public string? ParentName { get; set; }

    /// <summary>
    /// Worker-injected streaming metadata from StreamMeta KV after prepare/extract
    /// (<c>submitUsesPrefetchedMetaWhenCached</c>). Azure trusts the authenticated Worker
    /// caller — do not forward SPA-supplied meta on public submit bodies.
    /// </summary>
    public NonPodcastServiceItemMetaData? PrefetchedMeta { get; set; }

    /// <summary><c>add</c>, <c>continue</c>, or <c>cancel</c> after an unsupported-language prompt.</summary>
    public string? LanguageDecision { get; set; }

    /// <summary><c>select</c>, <c>continue</c>, or <c>cancel</c> after an ambiguous-identity prompt.</summary>
    public string? IdentityDecision { get; set; }

    /// <summary>Candidate <c>key</c> when <see cref="IdentityDecision"/> is <c>select</c> (e.g. <c>tmdb:123</c>).</summary>
    public string? SelectedIdentityKey { get; set; }

    /// <summary><c>overwrite</c>, <c>create-new</c>, or <c>cancel</c> after a service-link conflict prompt (#1416).</summary>
    public string? ServiceLinkConflictDecision { get; set; }

    /// <summary>The held episode an <c>overwrite</c> answer is for.</summary>
    public Guid? ServiceLinkConflictEpisodeId { get; set; }

    /// <summary>
    /// Set by <c>PostSubmitUrlHandler</c> from the caller's <c>curate</c> scope; never mapped from the request body.
    /// Only a curator is asked about, or may answer, a service-link conflict (#1416). Any other caller gets the
    /// pre-#1416 behaviour (create a new episode) whatever decision the body carries.
    /// </summary>
    public bool CanResolveServiceLinkConflict { get; set; }

    /// <summary>
    /// Set by <c>SubmitUrlController</c> from the <c>X-Submit-Staging: 1</c> request header; never mapped from the request
    /// body (#1813). <c>PostSubmitUrlHandler</c> also sets it for every caller without the <c>curate</c> scope while
    /// <c>submitStaging:Enabled</c> is on (#1864). With the flag on it stages the submit instead of persisting it.
    /// </summary>
    public bool StageRequested { get; set; }

    /// <summary>
    /// Set by <c>PostSubmitUrlHandler</c> from the caller's token (subject and <c>curate</c> or <c>submit</c> scope); never
    /// mapped from the request body (#1813). Null when the token carries no subject.
    /// </summary>
    public StagedSubmissionSubmitter? StagingSubmitter { get; set; }

    /// <summary>
    /// Set by <c>PostSubmitUrlHandler</c> to a full curator's subject; never mapped from the request body. When their
    /// submit adds the link without staging, items waiting for it are closed (#2339).
    /// </summary>
    public string? SupersedingCurator { get; set; }

    /// <summary>
    /// Isolated <c>required Uri</c> only means the JSON property was present.
    /// Submit needs a non-blank absolute http(s) URL.
    /// </summary>
    public bool HasUsableHttpUrl() => IsUsableHttpUrl(Url);

    /// <summary>True when any parent-target field was sent.</summary>
    public bool HasParentTarget() =>
        !string.IsNullOrWhiteSpace(ParentKind) || ParentId != null || !string.IsNullOrWhiteSpace(ParentName);

    /// <summary>
    /// The explicit news organisation / TV show / news show target, or null when none was sent. <paramref name="error"/> is set
    /// (and the result null) for an unknown kind, a missing / empty id, or parent and podcast fields together.
    /// </summary>
    public CatalogueParentTarget? GetParentTarget(out string? error)
    {
        error = null;
        if (!HasParentTarget())
        {
            return null;
        }

        if (PodcastId != null || !string.IsNullOrWhiteSpace(PodcastName))
        {
            error = "Send either parentKind/parentId/parentName or podcastId/podcastName, not both.";
            return null;
        }

        var kindText = ParentKind?.Trim();
        if (string.IsNullOrEmpty(kindText) || kindText.Any(char.IsDigit) ||
            !Enum.TryParse<CatalogueParentKind>(kindText, ignoreCase: true, out var kind) ||
            !Enum.IsDefined(kind) ||
            // Declared for the news podcast move only (ADR 0008); no submit route handles it yet.
            kind == CatalogueParentKind.NewsPodcast)
        {
            error = "parentKind must be 'NewsOrganisation', 'TvShow' or 'NewsShow'.";
            return null;
        }

        if (ParentId is not { } id || id == Guid.Empty)
        {
            error = "parentId is required with parentKind.";
            return null;
        }

        return new CatalogueParentTarget(kind, id, string.IsNullOrWhiteSpace(ParentName) ? null : ParentName.Trim());
    }

    public static bool TryParseUsableHttpUrl(string? value, [NotNullWhen(true)] out Uri url)
    {
        url = null!;
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        if (!Uri.TryCreate(value.Trim(), UriKind.RelativeOrAbsolute, out var parsed))
        {
            return false;
        }

        if (!IsUsableHttpUrl(parsed))
        {
            return false;
        }

        url = parsed;
        return true;
    }

    public static bool IsUsableHttpUrl(Uri? url) =>
        url is not null
        && !string.IsNullOrWhiteSpace(url.OriginalString)
        && url.IsAbsoluteUri
        && (url.Scheme == Uri.UriSchemeHttp || url.Scheme == Uri.UriSchemeHttps);
}
