using Api.Dtos;

namespace Api.Models;

public enum PodcastMergePreviewStatus
{
    Ok,
    BadRequest,
    NotFound,
    Failed
}

public record PodcastMergePreviewResult(
    PodcastMergePreviewStatus Status,
    PodcastMergePreviewResponse? Preview = null,
    string? Error = null);
