using Api.Models;

namespace Api.Services.News;

public interface INewsReportShowClearPreviewService
{
    Task<NewsReportShowClearPreview> PreviewAsync(
        NewsReportNewsShowMoveCommand command,
        CancellationToken cancellationToken);
}

public enum NewsReportShowClearPreviewStatus
{
    Planned,
    BadRequest,
    Failed
}

/// <summary>A planned clear. <see cref="Error"/> set means the write route would refuse the whole request.</summary>
public record NewsReportShowClearPreview(
    NewsReportShowClearPreviewStatus Status,
    NewsReportShowClearClassification? Classification = null,
    string? Error = null);
