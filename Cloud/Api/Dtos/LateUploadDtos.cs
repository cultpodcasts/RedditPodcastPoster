using System.Text.Json.Serialization;
using Api.Contracts;

namespace Api.Dtos;

/// <summary>What a person chose for a held late upload.</summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum LateUploadChoiceDto
{
    SameEpisode,
    NewEpisode,
    DoNotAdd
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum LateUploadStateDto
{
    Open,
    AwaitingApproval,
    Applying
}

/// <summary>
/// Query read model of <c>GET LateUploads</c> (#2308): every undecided late upload, oldest first.
/// </summary>
[ExportContract]
public sealed class LateUploadsResponse
{
    [JsonPropertyName("count")]
    [JsonPropertyOrder(10)]
    public int Count { get; init; }

    [JsonPropertyName("uploads")]
    [JsonPropertyOrder(20)]
    public LateUploadDto[] Uploads { get; init; } = [];
}

[ExportContract]
public sealed class LateUploadDto
{
    /// <summary>The hold id (use it in the decide route).</summary>
    [JsonPropertyName("id")]
    [JsonPropertyOrder(10)]
    public Guid Id { get; init; }

    [JsonPropertyName("podcastId")]
    [JsonPropertyOrder(20)]
    public Guid PodcastId { get; init; }

    [JsonPropertyName("podcastName")]
    [JsonPropertyOrder(30)]
    public string PodcastName { get; init; } = string.Empty;

    [JsonPropertyName("createdUtc")]
    [JsonPropertyOrder(40)]
    public DateTime CreatedUtc { get; init; }

    [JsonPropertyName("state")]
    [JsonPropertyOrder(50)]
    public LateUploadStateDto State { get; init; }

    [JsonPropertyName("title")]
    [JsonPropertyOrder(60)]
    public string Title { get; init; } = string.Empty;

    [JsonPropertyName("description")]
    [JsonPropertyOrder(70)]
    public string Description { get; init; } = string.Empty;

    [JsonPropertyName("release")]
    [JsonPropertyOrder(80)]
    public DateTime Release { get; init; }

    [JsonPropertyName("duration")]
    [JsonPropertyOrder(90)]
    public TimeSpan Length { get; init; }

    [JsonPropertyName("youTubeUrl")]
    [JsonPropertyOrder(100)]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Uri? YouTubeUrl { get; init; }

    [JsonPropertyName("spotifyUrl")]
    [JsonPropertyOrder(110)]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Uri? SpotifyUrl { get; init; }

    [JsonPropertyName("appleUrl")]
    [JsonPropertyOrder(120)]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Uri? AppleUrl { get; init; }

    [JsonPropertyName("imageUrl")]
    [JsonPropertyOrder(130)]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Uri? ImageUrl { get; init; }

    [JsonPropertyName("candidates")]
    [JsonPropertyOrder(140)]
    public LateUploadCandidateDto[] Candidates { get; init; } = [];

    /// <summary>The choice waiting for a supervisor, or being applied.</summary>
    [JsonPropertyName("pending")]
    [JsonPropertyOrder(150)]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public LateUploadPendingChoiceDto? Pending { get; init; }

    /// <summary>
    /// True when this caller may post a choice now. With <see cref="Pending"/> set, posting that same choice approves
    /// it (or retries it while <c>Applying</c>).
    /// </summary>
    [JsonPropertyName("canDecide")]
    [JsonPropertyOrder(160)]
    public bool CanDecide { get; init; }
}

[ExportContract]
public sealed class LateUploadCandidateDto
{
    [JsonPropertyName("episodeId")]
    [JsonPropertyOrder(10)]
    public Guid EpisodeId { get; init; }

    [JsonPropertyName("title")]
    [JsonPropertyOrder(20)]
    public string Title { get; init; } = string.Empty;

    [JsonPropertyName("release")]
    [JsonPropertyOrder(30)]
    public DateTime Release { get; init; }

    [JsonPropertyName("duration")]
    [JsonPropertyOrder(40)]
    public TimeSpan Length { get; init; }

    /// <summary>Which clues matched: <c>Length</c>, <c>Number</c>, <c>Title</c>, <c>Opening</c>.</summary>
    [JsonPropertyName("clues")]
    [JsonPropertyOrder(50)]
    public string[] Clues { get; init; } = [];
}

[ExportContract]
public sealed class LateUploadPendingChoiceDto
{
    [JsonPropertyName("choice")]
    [JsonPropertyOrder(10)]
    public LateUploadChoiceDto Choice { get; init; }

    [JsonPropertyName("episodeId")]
    [JsonPropertyOrder(20)]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Guid? EpisodeId { get; init; }

    [JsonPropertyName("atUtc")]
    [JsonPropertyOrder(30)]
    public DateTime AtUtc { get; init; }
}

/// <summary>Body of <c>POST LateUploads/{holdId}/decide</c> (#2308).</summary>
[ExportContract]
public sealed class LateUploadDecideRequest
{
    [JsonPropertyName("choice")]
    [JsonPropertyOrder(10)]
    public LateUploadChoiceDto? Choice { get; init; }

    /// <summary>The candidate, for <c>SameEpisode</c> only.</summary>
    [JsonPropertyName("episodeId")]
    [JsonPropertyOrder(20)]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Guid? EpisodeId { get; init; }
}
