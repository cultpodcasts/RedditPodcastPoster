using System.Text.Json.Serialization;

namespace Api.Dtos;

/// <summary>Body of POST tvshow/{tvShowId}/newsshow (#1644, Panorama path).</summary>
public class TvShowNewsShowMoveRequest
{
    /// <summary>The news organisation the new news show belongs to. Required.</summary>
    [JsonPropertyName("newsOrganisationId")]
    public Guid? NewsOrganisationId { get; set; }

    /// <summary>The news show's name, or null to reuse the TV show's name.</summary>
    [JsonPropertyName("newsShowName")]
    public string? NewsShowName { get; set; }
}
