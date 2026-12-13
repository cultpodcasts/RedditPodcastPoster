using RedditPodcastPoster.CloudflareRedirect.Models;

namespace Api.Services.Catalogue;

public enum CatalogueNameRedirectOutcome
{
    /// <summary>The name is not a live redirect source of its kind: the create may go ahead. The default, so an unconfigured test double never blocks.</summary>
    Clear = 0,

    /// <summary>The name is a live redirect source: creating would send the new item's URLs elsewhere. Nothing may be written.</summary>
    Blocked,

    /// <summary>The redirect store could not be read, so the name could not be checked. Nothing may be written; retry.</summary>
    Unavailable
}

/// <summary>
/// The result of <see cref="ICatalogueNameRedirectGuard.Check"/>. <see cref="Message"/> is the curator-facing text for
/// <see cref="CatalogueNameRedirectOutcome.Blocked"/> and <see cref="CatalogueNameRedirectOutcome.Unavailable"/>;
/// <see cref="RedirectKey"/> / <see cref="RedirectTarget"/> name the blocking redirect.
/// </summary>
public readonly record struct CatalogueNameRedirectCheck(
    CatalogueNameRedirectOutcome Outcome = CatalogueNameRedirectOutcome.Clear,
    string? Message = null,
    string? RedirectKey = null,
    string? RedirectTarget = null)
{
    public bool IsClear => Outcome == CatalogueNameRedirectOutcome.Clear;
}

/// <summary>
/// Refuses creating a news organisation, TV show or film whose name is a live redirect source of its own kind (an earlier
/// rename left <c>news/A</c>, <c>tv/A</c> or <c>film/A</c> pointing elsewhere), the same rule NewsShow creation applies
/// (#1768) and the shared read behind the rename loop guard (<c>IRedirectService.FindLiveCatalogueRedirect</c>). Every
/// creation site calls it, after its own existing-name check and before it allocates a file key or saves, so no site
/// duplicates the key rule. A failed KV read is <see cref="CatalogueNameRedirectOutcome.Unavailable"/>, never "clear".
/// </summary>
public interface ICatalogueNameRedirectGuard
{
    /// <summary>
    /// Checks <paramref name="name"/> against the live redirects of <paramref name="kind"/>. For
    /// <see cref="CatalogueRedirectKind.TvShow"/> the one <c>tv/{name}</c> key covers both a TV show rename and a
    /// TV-show-to-news-show redirect, which share that key space.
    /// </summary>
    Task<CatalogueNameRedirectCheck> Check(CatalogueRedirectKind kind, string name);
}
