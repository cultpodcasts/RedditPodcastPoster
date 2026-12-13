using Microsoft.Extensions.Logging;
using RedditPodcastPoster.CloudflareRedirect.Models;
using RedditPodcastPoster.CloudflareRedirect.Services;

namespace Api.Services.Catalogue;

public class CatalogueNameRedirectGuard(
    IRedirectService redirectService,
    ILogger<CatalogueNameRedirectGuard> logger) : ICatalogueNameRedirectGuard
{
    public async Task<CatalogueNameRedirectCheck> Check(CatalogueRedirectKind kind, string name)
    {
        var noun = Noun(kind);
        LiveCatalogueRedirect? blocking;
        try
        {
            blocking = await redirectService.FindLiveCatalogueRedirect(kind, name);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex,
                "{method}: Could not read the redirect store to check {noun} name '{name}'; not created.",
                nameof(Check), noun, name);
            return new CatalogueNameRedirectCheck(
                CatalogueNameRedirectOutcome.Unavailable,
                $"The redirect store could not be checked, so the {noun} was not created. Retry shortly");
        }

        if (blocking == null)
        {
            return new CatalogueNameRedirectCheck();
        }

        logger.LogWarning(
            "{method}: {noun} name '{name}' is a live redirect source '{key}' -> '{target}'; not created.",
            nameof(Check), noun, name, blocking.Key, blocking.Value);
        return new CatalogueNameRedirectCheck(
            CatalogueNameRedirectOutcome.Blocked,
            $"The name '{name}' is a live redirect source ('{blocking.Key}' -> '{blocking.Value}'), left by an earlier rename. A {noun} created with it would have its URLs redirected to '{blocking.Value}'. Choose another name, or remove the stale redirect first",
            blocking.Key,
            blocking.Value);
    }

    private static string Noun(CatalogueRedirectKind kind) => kind switch
    {
        CatalogueRedirectKind.NewsOrganisation => "news organisation",
        CatalogueRedirectKind.TvShow or CatalogueRedirectKind.TvShowToNewsShow => "TV show",
        CatalogueRedirectKind.Film => "film",
        CatalogueRedirectKind.NewsShow => "news show",
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null)
    };
}
