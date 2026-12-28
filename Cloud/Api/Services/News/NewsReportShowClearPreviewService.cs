using Api.Models;
using Microsoft.Extensions.Logging;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;

namespace Api.Services.News;

/// <summary>
/// Look-only trial run of clearing news reports' show (cultpodcasts/Api#412 D2): the write route's read-only checks
/// (<see cref="NewsReportShowClearChecks"/>) and nothing else. It takes no indexing lease, so it does not predict
/// the write route's transient "being indexed" refusal.
/// </summary>
public class NewsReportShowClearPreviewService(
    INewsReportRepository newsReportRepository,
    ITvShowEpisodeRepository tvShowEpisodeRepository,
    IFilmRepository filmRepository,
    INewsOrganisationRepository newsOrganisationRepository,
    ILogger<NewsReportShowClearPreviewService> logger) : INewsReportShowClearPreviewService
{
    public async Task<NewsReportShowClearPreview> PreviewAsync(
        NewsReportNewsShowMoveCommand command,
        CancellationToken cancellationToken)
    {
        if (NewsReportNewsShowMoveService.Validate(command) is { } invalid)
        {
            return new NewsReportShowClearPreview(NewsReportShowClearPreviewStatus.BadRequest, Error: invalid.Error);
        }

        try
        {
            var classification = await NewsReportShowClearChecks.Classify(
                command.ReportIds.Distinct().ToList(),
                newsReportRepository,
                tvShowEpisodeRepository,
                filmRepository,
                cancellationToken);
            var error = classification.Refusal;
            if (error is null)
            {
                var (_, missing) = await NewsReportShowClearChecks.FindOrganisations(
                    classification.ToClear, newsOrganisationRepository);
                if (missing is { } organisationId)
                {
                    error = NewsReportShowClearChecks.MissingOrganisation(organisationId);
                }
            }

            return new NewsReportShowClearPreview(NewsReportShowClearPreviewStatus.Planned, classification, error);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "{method}: Failed to preview clearing the news show on reports.", nameof(PreviewAsync));
            return new NewsReportShowClearPreview(NewsReportShowClearPreviewStatus.Failed);
        }
    }
}
