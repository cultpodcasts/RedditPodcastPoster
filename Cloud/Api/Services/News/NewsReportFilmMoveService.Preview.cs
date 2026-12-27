using RedditPodcastPoster.EntitySearchIndexer.D1Search;
using Api.Models;
using Api.Services.Catalogue;
using Api.Services.Episodes;
using Microsoft.Extensions.Logging;
using RedditPodcastPoster.Catalogue.Authority;
using RedditPodcastPoster.Catalogue.Identity;
using RedditPodcastPoster.EntitySearchIndexer.Extensions;
using RedditPodcastPoster.EntitySearchIndexer.Services;
using RedditPodcastPoster.Models.Catalogue;
using RedditPodcastPoster.Models.Cosmos;
using RedditPodcastPoster.Models.Films;
using RedditPodcastPoster.Models.News;
using RedditPodcastPoster.Persistence.Abstractions.FileKeys;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using RedditPodcastPoster.UrlShortening.Services;
using Api.Dtos;

namespace Api.Services.News;

public partial class NewsReportFilmMoveService
{
    public async Task<PlayableMovePreviewResponse?> PreviewAsync(
        NewsReportFilmMoveCommand command,
        CancellationToken cancellationToken)
    {
        if (command.Request.FilmId is { } existingFilmId && existingFilmId != Guid.Empty)
        {
            return FilmMovePreview.Refused(
                "Moving a news report into an existing film is not supported; omit filmId");
        }

        try
        {
            var report = await newsReportRepository.GetBy(item => item.Id == command.ReportId);
            var film = await filmRepository.GetFilm(command.ReportId);
            if (report is null)
            {
                return film is null
                    ? FilmMovePreview.Refused("News report not found")
                    : new PlayableMovePreviewResponse
                    {
                        WouldBeAccepted = true, TargetId = film.Id, TargetName = film.Name
                    };
            }

            if (report.Removed)
            {
                return FilmMovePreview.Refused("A removed news report cannot be moved to a film");
            }

            if (await tvShowEpisodeRepository.GetBy(item => item.Id == report.Id) is not null)
            {
                return FilmMovePreview.Refused(
                    "The news report id is already a TV episode. Finish the move to TV show instead");
            }

            var name = film?.Name;
            if (film is null)
            {
                var (stop, newName, _) = await FilmMoveTarget.PrepareNewFilm(
                    report.Title, report.Release, command.Request, filmRepository, identityEnricher,
                    nameRedirectGuard, logger, cancellationToken, report.Length);
                if (stop is not null)
                {
                    return FilmMovePreview.Stopped(stop);
                }

                name = newName;
            }

            return new PlayableMovePreviewResponse
            {
                WouldBeAccepted = true,
                CreatesTarget = film is null,
                TargetId = report.Id,
                TargetName = name,
                AddedServices = report.Services?.Keys.ToArray() ?? [],
                AddedSubjects = report.Subjects.ToArray()
            };
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "{method}: Failed to preview moving news report '{reportId}' to a film.",
                nameof(PreviewAsync), command.ReportId);
            return null;
        }
    }
}
