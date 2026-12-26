using Api.Dtos;

namespace Api.Services.Catalogue;

public interface ICatalogueIdentityLookupService
{
    Task<CatalogueIdentityLookupServiceResult> LookupAsync(
        CatalogueIdentityLookupRequest request,
        CancellationToken cancellationToken = default);
}

public enum CatalogueIdentityLookupServiceStatus
{
    Ok,
    BadRequest,

    /// <summary>TMDB could not be read on a lookup by id: retryable, and not a "no match".</summary>
    Unavailable
}

public sealed record CatalogueIdentityLookupServiceResult(
    CatalogueIdentityLookupServiceStatus Status,
    CatalogueIdentityLookupResponse? Response);
