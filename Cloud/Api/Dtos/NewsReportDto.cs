using System.Text.Json.Serialization;
using Api.Contracts;

namespace Api.Dtos;

[ExportContract]
public class NewsReportDto : PlayableFieldsDto
{
    /// <summary>
    /// The owning news organisation. Always set, including for a report in a news show (the show's
    /// <c>parentId</c> in search is the show id, so the organisation is read from here).
    /// </summary>
    [JsonPropertyName("newsOrganisationId")]
    public Guid NewsOrganisationId { get; set; }

    [JsonPropertyName("newsOrganisationName")]
    public string? NewsOrganisationName { get; set; }

    /// <summary>The news show the report belongs to (#1963); null for a desk report.</summary>
    [JsonPropertyName("newsShowId")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Guid? NewsShowId { get; set; }

    /// <summary>Denormalised name of <see cref="NewsShowId"/> (#1963); null for a desk report.</summary>
    [JsonPropertyName("newsShowName")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? NewsShowName { get; set; }
}
