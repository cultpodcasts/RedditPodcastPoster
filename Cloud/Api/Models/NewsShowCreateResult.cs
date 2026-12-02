namespace Api.Models;

public enum NewsShowCreateStatus
{
    Accepted,
    OrganisationNotFound,
    BadRequest,
    Conflict,

    /// <summary>The organisation's indexing lease is held (indexed or being deleted); nothing was written, retry shortly.</summary>
    Busy,
    Failed
}

public record NewsShowCreateResult(
    NewsShowCreateStatus Status,
    Guid? Id = null,
    string? Name = null,
    Guid? NewsOrganisationId = null,
    string? NewsOrganisationName = null,
    string? Error = null);
