using Api.Models;
using Microsoft.Extensions.Logging;
using RedditPodcastPoster.EntitySearchIndexer;
using RedditPodcastPoster.EntitySearchIndexer.Extensions;
using RedditPodcastPoster.EntitySearchIndexer.Services;
using RedditPodcastPoster.Models.Catalogue;
using RedditPodcastPoster.Models.News;
using RedditPodcastPoster.Models.TvShows;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using RedditPodcastPoster.UrlShortening.Services;

namespace Api.Services.News;

/// <summary>
/// Migrates one TV show and its TV episodes into a news show and news reports ("Panorama path", #1644), as
/// <see cref="CatalogueParentKindMapper.ToNewsReport(TvShowEpisode, NewsShow)"/> puts it: same playable ids, the
/// owning organisation from the show, search content kind TvShowEpisode → NewsReport. The order mirrors
/// <see cref="NewsReportTvShowMoveService"/>, so every failure stops before a TV episode row is lost:
/// <list type="number">
/// <item>Create the news show under the target organisation (<see cref="INewsShowService.CreateAsync"/>: org lease,
/// name clash, file key). A name clash refuses the whole migration with Conflict and writes nothing.</item>
/// <item>Copy the TV show's discovery <c>indexing</c> and <c>latestReleased</c> onto the show, so the hourly
/// indexer keeps finding new playables. An existing report with the episode id while the TV row exists is the
/// interrupted move, so it is reused, not saved twice.</item>
/// <item>Save each news report into the target organisation's partition.</item>
/// <item>Swap each search document under the same id to ContentKind NewsReport. On failure the TV rows are kept.</item>
/// <item>Re-read each report; if one is gone (a concurrent delete), stop with the TV rows kept.</item>
/// <item>Delete each TV episode row, then the TV show document (best effort).</item>
/// <item>Delete short-link records for the migrated reports (best effort).</item>
/// </list>
/// Re-sending resumes. Neither the TV show's file key nor its name route is kept: the news show has its own.
/// </summary>
public class TvShowNewsShowMoveService(
    ITvShowRepository tvShowRepository,
    ITvShowEpisodeRepository tvShowEpisodeRepository,
    INewsOrganisationRepository newsOrganisationRepository,
    INewsShowRepository newsShowRepository,
    INewsReportRepository newsReportRepository,
    IFilmRepository filmRepository,
    INewsShowService newsShowService,
    IPlayableSearchDocumentSwap searchSwap,
    IShortnerService shortnerService,
    ILogger<TvShowNewsShowMoveService> logger) : ITvShowNewsShowMoveService
{
    public async Task<TvShowNewsShowMoveResult> MoveAsync(
        TvShowNewsShowMoveCommand command,
        CancellationToken cancellationToken)
    {
        if (Validate(command) is { } invalid)
        {
            return invalid;
        }

        var show = await tvShowRepository.GetTvShow(command.TvShowId);
        if (show is null)
        {
            return new TvShowNewsShowMoveResult(TvShowNewsShowMoveStatus.NotFound, Error: "TV show not found");
        }

        var organisation = await newsOrganisationRepository.GetNewsOrganisation(command.NewsOrganisationId);
        if (organisation is null)
        {
            return new TvShowNewsShowMoveResult(TvShowNewsShowMoveStatus.NotFound, Error: "News organisation not found");
        }

        if (organisation.Removed == true)
        {
            return new TvShowNewsShowMoveResult(
                TvShowNewsShowMoveStatus.BadRequest, Error: "A removed news organisation cannot take a news show");
        }

        try
        {
            // Loaded up front so a re-send can tell an interrupted move (the show it created already
            // holds reports carrying episode ids) from a genuine name clash.
            var episodes = new List<TvShowEpisode>();
            await foreach (var episode in tvShowEpisodeRepository.GetByTvShowId(show.Id)
                               .WithCancellation(cancellationToken))
            {
                episodes.Add(episode);
            }

            var name = string.IsNullOrWhiteSpace(command.NewsShowName) ? show.Name.Trim() : command.NewsShowName.Trim();
            var created = await newsShowService.CreateAsync(
                new NewsShowCreateCommand
                {
                    Name = name,
                    NewsOrganisationId = organisation.Id,
                    Description = show.Description,
                    Language = show.Language,
                    SearchTerms = show.SearchTerms,
                    Publisher = show.PublisherName
                },
                cancellationToken);
            NewsShow? newsShow = null;
            if (created.Status == NewsShowCreateStatus.Accepted)
            {
                newsShow = await newsShowRepository.GetNewsShow(created.Id!.Value);
                if (newsShow is null)
                {
                    logger.LogError(
                        "{method}: News show '{showId}' was just created but is gone. TV show rows kept.",
                        nameof(MoveAsync), created.Id);
                    return new TvShowNewsShowMoveResult(TvShowNewsShowMoveStatus.Failed, Error: "The news show could not be read back; re-send to resume");
                }
            }
            else if (created.Status == NewsShowCreateStatus.Conflict && created.Id is { } existingShowId &&
                     await FindInterruptedMoveShow(existingShowId, episodes, cancellationToken) is { } interrupted)
            {
                logger.LogWarning(
                    "{method}: News show '{showId}' already exists with reports from TV show '{tvShowId}'; resuming the move.",
                    nameof(MoveAsync), interrupted.Id, show.Id);
                newsShow = interrupted;
            }

            if (newsShow is null)
            {
                return created.Status switch
                {
                    NewsShowCreateStatus.Conflict => new TvShowNewsShowMoveResult(
                        TvShowNewsShowMoveStatus.Conflict, Error: "A news show with this name already exists"),
                    NewsShowCreateStatus.OrganisationNotFound => new TvShowNewsShowMoveResult(
                        TvShowNewsShowMoveStatus.NotFound, Error: "News organisation not found"),
                    NewsShowCreateStatus.Busy => new TvShowNewsShowMoveResult(
                        TvShowNewsShowMoveStatus.Conflict,
                        Error: "The news organisation is being indexed. Nothing was moved; retry in a few minutes"),
                    _ => new TvShowNewsShowMoveResult(
                        TvShowNewsShowMoveStatus.Failed, Error: created.Error ?? "The news show could not be created")
                };
            }

            // Keep the TV show's discovery settings and latestReleased on the new show.
            newsShow.Indexing = show.Indexing;
            newsShow.LatestReleased = show.LatestReleased;
            await newsShowRepository.Save(newsShow);

            var reports = new List<NewsReport>();
            foreach (var episode in episodes)
            {
                var existingReport = await newsReportRepository.GetNewsReport(organisation.Id, episode.Id);
                if (existingReport is not null)
                {
                    logger.LogWarning(
                        "{method}: News report '{reportId}' already exists in news organisation '{orgId}' while TV episode still in TV show '{tvShowId}'; resuming the move.",
                        nameof(MoveAsync), episode.Id, organisation.Id, show.Id);
                    reports.Add(existingReport);
                    continue;
                }

                if (await filmRepository.GetFilm(episode.Id) is { } film)
                {
                    logger.LogError(
                        "{method}: TV episode '{episodeId}' is still in TV show '{tvShowId}' but film '{filmId}' has its id. TV rows kept.",
                        nameof(MoveAsync), episode.Id, show.Id, film.Id);
                    return new TvShowNewsShowMoveResult(
                        TvShowNewsShowMoveStatus.Conflict,
                        Error: "A TV episode id is already a film. Finish the move to film instead");
                }

                reports.Add(CatalogueParentKindMapper.ToNewsReport(episode, newsShow));
            }

            if (reports.Count > 0)
            {
                await newsReportRepository.Save(reports);
            }

            var documents = reports
                .Where(report => !CataloguePlayableSearchIndexEligibility.ShouldExcludeFromSearch(organisation, report))
                .Select(CataloguePlayableSearchDocument.For)
                .ToList();
            if (documents.Count > 0 && !await searchSwap.UploadAsync(documents, cancellationToken))
            {
                logger.LogError(
                    "{method}: Search swap failed for TV show '{tvShowId}' → news show '{showId}'. TV rows kept; re-send to resume.",
                    nameof(MoveAsync), show.Id, newsShow.Id);
                return new TvShowNewsShowMoveResult(TvShowNewsShowMoveStatus.Failed, Error: "Search swap failed. TV show rows kept; re-send to resume");
            }

            foreach (var report in reports)
            {
                if (await newsReportRepository.GetNewsReport(organisation.Id, report.Id) is null)
                {
                    logger.LogError(
                        "{method}: News report '{reportId}' is gone (changed concurrently). TV rows kept; re-send to resume.",
                        nameof(MoveAsync), report.Id);
                    return new TvShowNewsShowMoveResult(TvShowNewsShowMoveStatus.Failed, Error: "A news report is gone; re-send to resume");
                }
            }

            foreach (var episode in episodes)
            {
                await tvShowEpisodeRepository.Delete(show.Id, episode.Id);
            }

            await tvShowRepository.Delete(show.Id);
            foreach (var report in reports)
            {
                await NewsReportMoveSource.DeleteShortLink(shortnerService, logger, report);
            }

            logger.LogInformation(
                "Migrated TV show '{tvShowName}' ('{tvShowId}') to news show '{showName}' ('{showId}') under news organisation '{orgName}' ({count} report(s)).",
                show.Name, show.Id, newsShow.Name, newsShow.Id, organisation.Name, reports.Count);
            return new TvShowNewsShowMoveResult(
                TvShowNewsShowMoveStatus.Accepted, show.Id, newsShow.Id, newsShow.Name.Trim(),
                reports.Select(report => report.Id).ToList());
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "{method}: Failed to migrate TV show '{tvShowId}' to a news show.",
                nameof(MoveAsync), command.TvShowId);
            return new TvShowNewsShowMoveResult(TvShowNewsShowMoveStatus.Failed, command.TvShowId);
        }
    }

    /// <summary>
    /// The show <paramref name="newsShowId"/> is the interrupted move of the same migration when it already
    /// carries a news report with one of the TV show's episode ids. A same-named show with other reports (or
    /// none) is a genuine name clash, and the migration is refused instead of joining.
    /// </summary>
    private async Task<NewsShow?> FindInterruptedMoveShow(
        Guid newsShowId, IReadOnlyList<TvShowEpisode> episodes, CancellationToken cancellationToken)
    {
        if (episodes.Count == 0)
        {
            return null;
        }

        var candidate = await newsShowRepository.GetNewsShow(newsShowId);
        if (candidate is null)
        {
            return null;
        }

        var episodeIds = episodes.Select(episode => episode.Id).ToList();
        await foreach (var report in newsReportRepository
                           .GetByNewsOrganisationId(
                               candidate.NewsOrganisationId,
                               report => report.NewsShowId == candidate.Id && episodeIds.Contains(report.Id))
                           .WithCancellation(cancellationToken))
        {
            return candidate;
        }

        return null;
    }

    private static TvShowNewsShowMoveResult? Validate(TvShowNewsShowMoveCommand command)
    {
        if (command.NewsOrganisationId == Guid.Empty)
        {
            return new TvShowNewsShowMoveResult(TvShowNewsShowMoveStatus.BadRequest, Error: "Give newsOrganisationId");
        }

        if (command.NewsShowName is { } name && string.IsNullOrWhiteSpace(name))
        {
            return new TvShowNewsShowMoveResult(TvShowNewsShowMoveStatus.BadRequest, Error: "News show name cannot be empty");
        }

        return null;
    }
}
