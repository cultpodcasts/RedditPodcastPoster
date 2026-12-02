using System.Text.Json.Serialization;

namespace Api.Dtos;

/// <summary>PATCH body for <c>newsshow/{id}</c>: the shared publisher fields, service ids, and additional YouTube channels.</summary>
public class NewsShowChangeRequest : ServiceIdsChangeRequest
{
    [JsonPropertyName("additionalYouTubeChannels")]
    public AdditionalYouTubeChannelDto[]? AdditionalYouTubeChannels { get; set; }

    [JsonPropertyName("additionalYouTubeChannelIds")]
    public string[]? AdditionalYouTubeChannelIds { get; set; }
}
