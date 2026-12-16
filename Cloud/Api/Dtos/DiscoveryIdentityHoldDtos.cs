using System.Text.Json.Serialization;
using Api.Contracts;

namespace Api.Dtos;

/// <summary>
/// Query read model of <c>GET DiscoveryCuration/holds</c> (#1703): every open discovery identity hold, oldest first.
/// <see cref="Count"/> is the Discovery tab badge (the list length); a client that only needs the badge reads it and
/// ignores <see cref="Holds"/>.
/// </summary>
[ExportContract]
public sealed class DiscoveryIdentityHoldsResponse
{
    [JsonPropertyName("count")]
    [JsonPropertyOrder(10)]
    public int Count { get; init; }

    [JsonPropertyName("holds")]
    [JsonPropertyOrder(20)]
    public DiscoveryIdentityHoldDto[] Holds { get; init; } = [];
}

/// <summary>
/// One ambiguous shared-channel YouTube video waiting for a curator's podcast choice. <see cref="Id"/> is the discovery
/// result id (use it in the resolve / dismiss routes).
/// </summary>
[ExportContract]
public sealed class DiscoveryIdentityHoldDto
{
    [JsonPropertyName("id")]
    [JsonPropertyOrder(10)]
    public Guid Id { get; init; }

    /// <summary>The discovery report that holds the result.</summary>
    [JsonPropertyName("discoveryResultsDocumentId")]
    [JsonPropertyOrder(20)]
    public Guid DiscoveryResultsDocumentId { get; init; }

    [JsonPropertyName("createdUtc")]
    [JsonPropertyOrder(30)]
    public DateTime CreatedUtc { get; init; }

    [JsonPropertyName("videoId")]
    [JsonPropertyOrder(40)]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? VideoId { get; init; }

    [JsonPropertyName("videoUrl")]
    [JsonPropertyOrder(50)]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Uri? VideoUrl { get; init; }

    [JsonPropertyName("title")]
    [JsonPropertyOrder(60)]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Title { get; init; }

    [JsonPropertyName("thumbnailUrl")]
    [JsonPropertyOrder(70)]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Uri? ThumbnailUrl { get; init; }

    [JsonPropertyName("channelId")]
    [JsonPropertyOrder(80)]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ChannelId { get; init; }

    [JsonPropertyName("channelTitle")]
    [JsonPropertyOrder(90)]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ChannelTitle { get; init; }

    /// <summary>The podcasts that share the channel; the curator's choice is one of these.</summary>
    [JsonPropertyName("candidates")]
    [JsonPropertyOrder(100)]
    public DiscoveryIdentityHoldCandidateDto[] Candidates { get; init; } = [];

    /// <summary>The candidate to select by default; omitted when the result makes none obvious.</summary>
    [JsonPropertyName("preselectedPodcastId")]
    [JsonPropertyOrder(110)]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Guid? PreselectedPodcastId { get; init; }
}

[ExportContract]
public sealed class DiscoveryIdentityHoldCandidateDto
{
    [JsonPropertyName("podcastId")]
    [JsonPropertyOrder(10)]
    public Guid PodcastId { get; init; }

    [JsonPropertyName("name")]
    [JsonPropertyOrder(20)]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Name { get; init; }
}

/// <summary>Body of <c>POST DiscoveryCuration/holds/{holdId}/resolve</c> (#1703): the chosen candidate podcast.</summary>
[ExportContract]
public sealed class DiscoveryIdentityHoldResolveRequest
{
    [JsonPropertyName("podcastId")]
    [JsonPropertyOrder(10)]
    public Guid PodcastId { get; init; }
}
