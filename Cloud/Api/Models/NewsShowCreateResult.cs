namespace Api.Models;

public enum NewsShowCreateStatus
{
    Accepted,
    OrganisationNotFound,
    BadRequest,
    Conflict,

    /// <summary>The organisation's indexing lease is held (indexed or being deleted); nothing was written, retry shortly.</summary>
    Busy,

    /// <summary>The name is a live <c>newsshow/{name}</c> redirect source (an earlier rename); nothing was written (#1768).</summary>
    RedirectConflict,

    /// <summary>The redirect store could not be read, so the name could not be checked; nothing was written, retry (#1768).</summary>
    RedirectCheckUnavailable,
    Failed
}

public record NewsShowCreateResult(
    NewsShowCreateStatus Status,
    Guid? Id = null,
    string? Name = null,
    Guid? NewsOrganisationId = null,
    string? NewsOrganisationName = null,
    string? Error = null,
    string? RedirectKey = null,
    string? RedirectTarget = null);
