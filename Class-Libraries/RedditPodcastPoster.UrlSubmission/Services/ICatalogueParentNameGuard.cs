namespace RedditPodcastPoster.UrlSubmission.Services;

/// <summary>The kind of catalogue item a URL submit is about to create.</summary>
public enum CatalogueCreationKind
{
    NewsOrganisation,
    TvShow,
    Film
}

public enum CatalogueParentNameOutcome
{
    /// <summary>The name is not a live redirect source of its kind (or no redirect store is configured): the create may go ahead. The default.</summary>
    Clear = 0,

    /// <summary>The name is a live redirect source: creating would send the new item's URLs elsewhere. Nothing may be written.</summary>
    Blocked,

    /// <summary>The redirect store could not be read, so the name could not be checked. Nothing may be written; retry.</summary>
    Unavailable
}

/// <summary>The result of <see cref="ICatalogueParentNameGuard.Check"/>; mirrors the Api's <c>CatalogueNameRedirectCheck</c>.</summary>
public readonly record struct CatalogueParentNameCheck(
    CatalogueParentNameOutcome Outcome = CatalogueParentNameOutcome.Clear,
    string? Message = null,
    string? RedirectKey = null,
    string? RedirectTarget = null)
{
    public bool IsClear => Outcome == CatalogueParentNameOutcome.Clear;
}

/// <summary>
/// A URL submit refused because the name of the news organisation, TV show or film it would create is a live redirect
/// source (<see cref="CatalogueParentNameOutcome.Blocked"/>), or because the redirect store could not be read
/// (<see cref="CatalogueParentNameOutcome.Unavailable"/>, retryable). Nothing was written. Carried on
/// <see cref="Models.SubmitResult"/> and <see cref="Models.CreateParentFromOwnerResult"/>.
/// </summary>
public sealed record CatalogueNameRedirectRefusal(
    CatalogueParentNameOutcome Outcome,
    string Message,
    string? RedirectKey = null,
    string? RedirectTarget = null)
{
    public bool IsRetryable => Outcome == CatalogueParentNameOutcome.Unavailable;

    public static CatalogueNameRedirectRefusal From(CatalogueParentNameCheck check) =>
        new(check.Outcome, check.Message ?? "The name could not be checked against the redirect store.",
            check.RedirectKey, check.RedirectTarget);
}

/// <summary>
/// The URL-submit creation sites (<c>CatalogueKindSubmitter</c>, <c>CatalogueParentFromOwnerCreator</c>) call this
/// after their existing-name / existing-parent match and before any file key or save, so an existing parent (and a
/// resume onto it) never reads the redirect store. The redirect store is Api-only configuration: the default
/// registration (<see cref="NoOpCatalogueParentNameGuard"/>) is always Clear, and the Api overrides it with a guard over
/// its <c>ICatalogueNameRedirectGuard</c>. A host that does not override it does not check redirects.
/// </summary>
public interface ICatalogueParentNameGuard
{
    Task<CatalogueParentNameCheck> Check(
        CatalogueCreationKind kind,
        string name,
        CancellationToken cancellationToken = default);
}

/// <summary>Default for hosts without a redirect store (Discovery, Indexer, console apps): never blocks.</summary>
public sealed class NoOpCatalogueParentNameGuard : ICatalogueParentNameGuard
{
    public Task<CatalogueParentNameCheck> Check(
        CatalogueCreationKind kind,
        string name,
        CancellationToken cancellationToken = default) =>
        Task.FromResult(new CatalogueParentNameCheck());
}
