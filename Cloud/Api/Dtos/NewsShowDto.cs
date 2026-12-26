using System.Text.Json.Serialization;
using Api.Contracts;

namespace Api.Dtos;

[ExportContract]
public class NewsShowDto : ServiceIdsDto
{
    [JsonPropertyName("newsOrganisationId")]
    public Guid NewsOrganisationId { get; set; }

    [JsonPropertyName("newsOrganisationName")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? NewsOrganisationName { get; set; }

    /// <summary>
    /// From the show's <c>additionalYouTubeChannels</c> (#1616): the show's YouTube channels beside
    /// <c>youTubeChannelId</c>, each with its optional playlist on that channel. Empty when none.
    /// </summary>
    [JsonPropertyName("additionalYouTubeChannels")]
    public AdditionalYouTubeChannelDto[] AdditionalYouTubeChannels { get; set; } = [];

    /// <summary>
    /// The channel ids of <see cref="AdditionalYouTubeChannels"/>, in the same order. Empty when none.
    /// </summary>
    [JsonPropertyName("additionalYouTubeChannelIds")]
    public string[] AdditionalYouTubeChannelIds { get; set; } = [];
}
