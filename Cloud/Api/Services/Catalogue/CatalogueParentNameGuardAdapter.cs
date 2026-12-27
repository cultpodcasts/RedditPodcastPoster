using RedditPodcastPoster.CloudflareRedirect.Models;
using RedditPodcastPoster.UrlSubmission.Services;

namespace Api.Services.Catalogue;

/// <summary>
/// The Api's <see cref="ICatalogueParentNameGuard"/> (#1792): the URL-submit creation sites ask this, and it answers
/// from the same <see cref="ICatalogueNameRedirectGuard"/> the Api create / move flows use, so the key and case rules
/// live in one place. Registered after <c>AddUrlSubmission</c>, replacing the no-op default that hosts without the
/// redirect store (Discovery, Indexer, console apps) keep.
/// </summary>
public class CatalogueParentNameGuardAdapter(ICatalogueNameRedirectGuard redirectGuard) : ICatalogueParentNameGuard
{
    public async Task<CatalogueParentNameCheck> Check(
        CatalogueCreationKind kind,
        string name,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var check = await redirectGuard.Check(ToRedirectKind(kind), name);
        return new CatalogueParentNameCheck(
            check.Outcome switch
            {
                CatalogueNameRedirectOutcome.Blocked => CatalogueParentNameOutcome.Blocked,
                CatalogueNameRedirectOutcome.Unavailable => CatalogueParentNameOutcome.Unavailable,
                _ => CatalogueParentNameOutcome.Clear
            },
            check.Message,
            check.RedirectKey,
            check.RedirectTarget);
    }

    private static CatalogueRedirectKind ToRedirectKind(CatalogueCreationKind kind) => kind switch
    {
        CatalogueCreationKind.NewsOrganisation => CatalogueRedirectKind.NewsOrganisation,
        CatalogueCreationKind.TvShow => CatalogueRedirectKind.TvShow,
        CatalogueCreationKind.Film => CatalogueRedirectKind.Film,
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null)
    };
}
