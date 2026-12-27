namespace Api.Models;

/// <summary>
/// Command to create a <c>NewsShow</c> under an existing <c>NewsOrganisation</c> (#1642). Wire names live on
/// <see cref="Dtos.NewsShowCreateRequest"/>; the controller maps it here with <c>ToModel()</c>.
/// </summary>
public class NewsShowCreateCommand
{
    public string? Name { get; set; }

    public Guid NewsOrganisationId { get; set; }

    public string? Description { get; set; }

    public string? Publisher { get; set; }

    public string? Language { get; set; }

    public string? SearchTerms { get; set; }

    /// <summary>Internal migration fields set by TV show -> news show move (#1644); not exposed on HTTP create DTO.</summary>
    public bool? Removed { get; set; }

    public bool? IndexRemoved { get; set; }

    public string[]? KnownTerms { get; set; }

    public Guid? MigratedFromTvShowId { get; set; }
}
