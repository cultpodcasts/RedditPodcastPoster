using System.Text.Json.Serialization;

namespace Api.Dtos;

/// <summary>
/// Command outcome for POST episode/{podcastId}/{episodeId}/tvshow. The client opens
/// <c>/tv/{tvShowName}/{shortId}</c> and GETs the TV episode for its read model.
/// </summary>
public sealed class EpisodeTvShowMoveResponse
{
    [JsonPropertyName("tvShowId")]
    public Guid? TvShowId { get; init; }

    [JsonPropertyName("tvShowName")]
    public string? TvShowName { get; init; }

    /// <summary>The TV episode id (the moved episode keeps its id).</summary>
    [JsonPropertyName("episodeId")]
    public Guid? EpisodeId { get; init; }

    /// <summary>True when the move created the TV show.</summary>
    [JsonPropertyName("createdShow")]
    public bool CreatedShow { get; init; }

    [JsonPropertyName("error")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Error { get; init; }

    [JsonPropertyName("failureIndexing")]
    public bool FailureIndexing { get; init; }

    /// <summary>
    /// Move of a news report only: the source news organisation, when the move left it with no reports, so the client
    /// can offer to retire it (PATCH newsorganisation/{id} with removed). Omitted otherwise.
    /// </summary>
    [JsonPropertyName("emptiedNewsOrganisationId")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Guid? EmptiedNewsOrganisationId { get; init; }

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
