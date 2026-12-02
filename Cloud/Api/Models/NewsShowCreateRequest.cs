using System.Text.Json.Serialization;

namespace Api.Models;

/// <summary>POST body for <c>newsshow</c>: creates a <c>NewsShow</c> under an existing <c>NewsOrganisation</c> (#1642).</summary>
public class NewsShowCreateRequest
{
    [JsonPropertyName("name")]
    public string? Name { get; set; }

    [JsonPropertyName("newsOrganisationId")]
    public Guid NewsOrganisationId { get; set; }

    [JsonPropertyName("description")]
    public string? Description { get; set; }

    [JsonPropertyName("publisher")]
    public string? Publisher { get; set; }

    [JsonPropertyName("language")]
    public string? Language { get; set; }

    [JsonPropertyName("searchTerms")]
    public string? SearchTerms { get; set; }
}
