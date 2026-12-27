using System.Text.Json.Serialization;
using Api.Contracts;

namespace Api.Dtos;

/// <summary>Command outcome for POST episode/{podcastId}/{episodeId}/tvshow-trailer. The client GETs the TV show for its read model.</summary>
[ExportContract]
public sealed class EpisodeTvShowTrailerAttachResponse
{
    [JsonPropertyName("tvShowId")]
    public Guid? TvShowId { get; init; }

    [JsonPropertyName("tvShowName")]
    public string? TvShowName { get; init; }

    [JsonPropertyName("error")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Error { get; init; }

    [JsonPropertyName("failureIndexing")]
    public bool FailureIndexing { get; init; }

    /// <summary>True when the request had <c>createShow</c> and this call created the show.</summary>
    [JsonPropertyName("showCreated")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool ShowCreated { get; init; }

    /// <summary>True on a 409 whose cause is transient (the redirect store could not be read, nothing was written).</summary>
    [JsonPropertyName("retryable")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? Retryable { get; init; }

    /// <summary>The live <c>tv/{name}</c> redirect that blocked creating the TV show (#1790).</summary>
    [JsonPropertyName("redirectKey")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? RedirectKey { get; init; }

    [JsonPropertyName("redirectTarget")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? RedirectTarget { get; init; }
}
