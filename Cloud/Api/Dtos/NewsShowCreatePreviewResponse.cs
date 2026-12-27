using System.Text.Json.Serialization;
using Api.Contracts;

namespace Api.Dtos;

/// <summary>
/// Query read model of <c>POST newsshow/preview</c> (cultpodcasts/Api#501): what <c>POST newsshow</c> would do with
/// the same body. Nothing is changed.
/// </summary>
[ExportContract]
public class NewsShowCreatePreviewResponse
{
    /// <summary>False when the write would refuse the request; <see cref="Error"/> says why.</summary>
    [JsonPropertyName("wouldBeAccepted")]
    public bool WouldBeAccepted { get; set; }

    [JsonPropertyName("name")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Name { get; set; }

    [JsonPropertyName("newsOrganisationId")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Guid? NewsOrganisationId { get; set; }

    [JsonPropertyName("newsOrganisationName")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? NewsOrganisationName { get; set; }

    /// <summary>The news show that already has the name; its organisation is in the fields above.</summary>
    [JsonPropertyName("existingNewsShowId")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Guid? ExistingNewsShowId { get; set; }

    [JsonPropertyName("error")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Error { get; set; }

    [JsonPropertyName("retryable")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? Retryable { get; set; }

    [JsonPropertyName("redirectKey")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? RedirectKey { get; set; }

    [JsonPropertyName("redirectTarget")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? RedirectTarget { get; set; }
}
