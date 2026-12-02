namespace Api.Models;

public enum NewsShowCreateStatus
{
    Accepted,
    OrganisationNotFound,
    BadRequest,
    Conflict,
    Failed
}

public record NewsShowCreateResult(
    NewsShowCreateStatus Status,
    Guid? Id = null,
    string? Name = null,
    Guid? NewsOrganisationId = null,
    string? NewsOrganisationName = null,
    string? Error = null);
