using System.Text.Json.Serialization;
using Api.Contracts;

namespace Api.Dtos;

/// <summary>
/// Command outcome of <c>POST podcast/index/{name}/backlog</c> (HTTP 202, #1668): the confirm has been accepted and runs
/// in the background. It carries the job id and where to poll; the client GETs <see cref="StatusPath"/> for progress
/// (CQRS: the command never returns the indexed episodes).
/// </summary>
[ExportContract]
public sealed class IndexPodcastBacklogAcceptedResponse
{
    [JsonPropertyName("status")]
    public string Status { get; init; } = "Queued";

    [JsonPropertyName("jobId")]
    public Guid? JobId { get; init; }

    [JsonPropertyName("enqueuedUtc")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DateTime? EnqueuedUtc { get; init; }

    /// <summary>Episodes an earlier job of the same preview already saved, which this job skips. Omitted when 0.</summary>
    [JsonPropertyName("resumedFromEpisode")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int ResumedFromEpisode { get; init; }

    /// <summary>Relative path clients poll for progress (<c>GET podcast/index/{name}/backlog/status</c>).</summary>
    [JsonPropertyName("statusPath")]
    public string? StatusPath { get; init; }
}
