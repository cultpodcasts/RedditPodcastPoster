using Api.Models;
using Microsoft.Extensions.Logging;
using RedditPodcastPoster.Models.News;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using RedditPodcastPoster.PodcastServices.Updaters;
using RedditPodcastPoster.UrlShortening.Services;

namespace Api.Services.News;

/// <summary>
/// Moves news reports onto a news show or to the desk (clears the show), keeping their ids (#1644). A report's
/// Cosmos partition is its news organisation, so:
/// <list type="number">
/// <item>Reports already in the show's organisation are a field patch (<c>newsShowId</c> /
/// <c>newsShowName</c>): re-project and save in place. Search documents do not carry the show (slice 4), so no
/// search swap is needed and short links keep resolving.</item>
/// <item>Reports from another organisation move organisations first, via
/// <see cref="INewsReportOrganisationMoveService"/> (which saves into the target partition, swaps search, deletes
/// the source rows and drops short links), then carry the show's fields on the target copy.</item>
/// </list>
/// Clearing the show (no target) only patches the show fields, in each report's own organisation.
/// The whole request holds the parent indexing leases on the target organisation and show, so an indexer pass
/// cannot write a report after it was read. If the show or its organisation is being indexed the request is
/// refused (409, nothing written). Re-sending resumes: a report already carrying the target show is reported as
/// already moved.
/// </summary>
public class NewsReportNewsShowMoveService(
    INewsShowRepository newsShowRepository,
    INewsOrganisationRepository newsOrganisationRepository,
    INewsReportRepository newsReportRepository,
    ITvShowEpisodeRepository tvShowEpisodeRepository,
    IFilmRepository filmRepository,
    INewsReportOrganisationMoveService organisationMoveService,
    IShortnerService shortnerService,
    IParentIndexingLockStore indexingLockStore,
    TimeProvider timeProvider,
    ILogger<NewsReportNewsShowMoveService> logger) : INewsReportNewsShowMoveService
{
    private const int LookupChunkSize = 100;

    /// <summary>Lock-marker source, so a log of a refused index names the move.</summary>
    public const string LockSource = "NewsReportNewsShowMove";

    public async Task<NewsReportNewsShowMoveResult> MoveAsync(
        NewsReportNewsShowMoveCommand command,
        CancellationToken cancellationToken)
    {
        if (Validate(command) is { } invalid)
        {
            return invalid;
        }

        try
        {
            var requestedIds = command.ReportIds.Distinct().ToList();
            var reports = await FindReports(requestedIds, cancellationToken);
            var others = await FindOtherPlayables(requestedIds, cancellationToken);

            if (command.TargetNewsShowId is null)
            {
                return await ClearShow(requestedIds, reports, others, cancellationToken);
            }

            var show = await newsShowRepository.GetNewsShow(command.TargetNewsShowId.Value);
            if (show is null)
            {
                return new NewsReportNewsShowMoveResult(
                    NewsReportNewsShowMoveStatus.NotFound, Error: "News show not found");
            }

            if (show.Removed == true)
            {
                return new NewsReportNewsShowMoveResult(
                    NewsReportNewsShowMoveStatus.BadRequest, show.Id, show.Name.Trim(),
                    Error: "A removed news show cannot take reports");
            }

            var targetOrg = await newsOrganisationRepository.GetNewsOrganisation(show.NewsOrganisationId);
            if (targetOrg is null)
            {
                return new NewsReportNewsShowMoveResult(
                    NewsReportNewsShowMoveStatus.NotFound, Error: "News show organisation not found");
            }

            if (targetOrg.Removed == true)
            {
                return new NewsReportNewsShowMoveResult(
                    NewsReportNewsShowMoveStatus.BadRequest, show.Id, show.Name.Trim(),
                    Error: "A removed news organisation cannot take reports");
            }

            var (notFound, conflicts, alreadyMoved, sameOrg, crossOrg) =
                Classify(requestedIds, reports, others, show);

            var duplicates = await DuplicateVideosInTargetShow(show, [.. sameOrg, .. crossOrg], cancellationToken);
            conflicts.AddRange(duplicates);
            sameOrg.RemoveAll(report => duplicates.Contains(report.Id));
            crossOrg.RemoveAll(report => duplicates.Contains(report.Id));

            if (notFound.Count > 0 || conflicts.Count > 0)
            {
                logger.LogWarning(
                    "{method}: Refused moving {requested} report(s) to news show '{showId}': {notFound} not found, {conflicts} conflicting. Nothing written.",
                    nameof(MoveAsync), requestedIds.Count, show.Id, notFound.Count, conflicts.Count);
                return new NewsReportNewsShowMoveResult(
                    notFound.Count > 0
                        ? NewsReportNewsShowMoveStatus.NotFound
                        : NewsReportNewsShowMoveStatus.Conflict,
                    show.Id,
                    show.Name.Trim(),
                    [],
                    alreadyMoved,
                    notFound,
                    conflicts,
                    Error: notFound.Count > 0
                        ? "Some report ids are not news reports. Nothing was moved"
                        : "Some report ids are a TV episode, a film, or a YouTube video the target show already has as another report. Nothing was moved");
            }

            // Cross-organisation reports: move organisations first (that service leases the two organisations, swaps
            // search, deletes the source rows and drops short links). No show is attached yet.
            var movedAcross = new List<Guid>();
            foreach (var group in crossOrg.GroupBy(report => report.NewsOrganisationId))
            {
                var move = await organisationMoveService.MoveAsync(
                    new NewsReportOrganisationMoveCommand(
                        group.Key, show.NewsOrganisationId, group.Select(report => report.Id).ToList(), false),
                    cancellationToken);
                if (move.Status != NewsReportOrganisationMoveStatus.Accepted)
                {
                    logger.LogError(
                        "{method}: Organisation move of {count} report(s) from news organisation '{sourceId}' to '{targetId}' failed. Re-send to resume.",
                        nameof(MoveAsync), group.Count(), group.Key, show.NewsOrganisationId);
                    return new NewsReportNewsShowMoveResult(
                        NewsReportNewsShowMoveStatus.Failed, show.Id, show.Name.Trim(), movedAcross, alreadyMoved,
                        Error: move.Error ?? "The organisation move did not finish. Reports not yet moved are still in the source; re-send to resume");
                }

                movedAcross.AddRange(move.MovedReportIds ?? []);
            }

            await using var showLease = await TryLease(show.Id);
            if (showLease is null)
            {
                return Busy(show.Id, show);
            }

            await using var orgLease = await TryLease(show.NewsOrganisationId);
            if (orgLease is null)
            {
                return Busy(show.Id, show);
            }

            var toAttach = new List<(NewsReport Report, bool CrossOrg)>(
                sameOrg.Select(report => (Report: report, CrossOrg: false)));
            foreach (var id in movedAcross)
            {
                var targetCopy = await newsReportRepository.GetNewsReport(show.NewsOrganisationId, id);
                if (targetCopy is not null)
                {
                    toAttach.Add((targetCopy, true));
                }
            }

            var moved = new List<Guid>();
            foreach (var (report, crossOrgMove) in toAttach)
            {
                report.SetNewsShowProperties(show);
                await newsReportRepository.Save(report);
                moved.Add(report.Id);
                if (crossOrgMove)
                {
                    // The organisation move already dropped the short link; the id stayed the same, so nothing to do.
                    await NewsReportMoveSource.DeleteShortLink(shortnerService, logger, report);
                }
            }

            await RaiseLatestReleased(show, toAttach.Select(x => x.Report));

            logger.LogInformation(
                "Moved {count} news report(s) to news show '{showName}' ('{showId}'), {alreadyMoved} already there.",
                moved.Count, show.Name, show.Id, alreadyMoved.Count);
            return new NewsReportNewsShowMoveResult(
                NewsReportNewsShowMoveStatus.Accepted, show.Id, show.Name.Trim(), moved, alreadyMoved);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "{method}: Failed moving reports to news show '{showId}'. Reports not yet moved are kept; re-send to resume.",
                nameof(MoveAsync), command.TargetNewsShowId);
            return new NewsReportNewsShowMoveResult(NewsReportNewsShowMoveStatus.Failed, command.TargetNewsShowId,
                Error: "Unable to move the reports. Reports not yet moved are kept; re-send to resume");
        }
    }

    private async Task<NewsReportNewsShowMoveResult> ClearShow(
        IReadOnlyList<Guid> requestedIds,
        IReadOnlyDictionary<Guid, List<NewsReport>> reports,
        HashSet<Guid> others,
        CancellationToken cancellationToken)
    {
        var notFound = new List<Guid>();
        var conflicts = new List<Guid>();
        var toClear = new List<NewsReport>();
        var alreadyMoved = new List<Guid>();
        foreach (var id in requestedIds)
        {
            var copies = reports.GetValueOrDefault(id) ?? [];
            if (others.Contains(id) || copies.Count > 1)
            {
                conflicts.Add(id);
            }
            else if (copies.Count == 0)
            {
                notFound.Add(id);
            }
            else if (copies[0].NewsShowId is null)
            {
                alreadyMoved.Add(id);
            }
            else
            {
                toClear.Add(copies[0]);
            }
        }

        if (notFound.Count > 0 || conflicts.Count > 0)
        {
            return new NewsReportNewsShowMoveResult(
                notFound.Count > 0
                    ? NewsReportNewsShowMoveStatus.NotFound
                    : NewsReportNewsShowMoveStatus.Conflict,
                AlreadyMovedReportIds: alreadyMoved,
                NotFoundReportIds: notFound,
                ConflictReportIds: conflicts,
                Error: notFound.Count > 0
                    ? "Some report ids are not news reports. Nothing was moved"
                    : "Some report ids are a TV episode or a film. Nothing was moved");
        }
        var leasesByOrg = new List<IAsyncDisposable>();
        try
        {
            foreach (var orgId in toClear.Select(report => report.NewsOrganisationId).Distinct())
            {
                var lease = await TryLease(orgId);
                if (lease is null)
                {
                    foreach (var held in leasesByOrg)
                    {
                        await held.DisposeAsync();
                    }

                    return new NewsReportNewsShowMoveResult(
                        NewsReportNewsShowMoveStatus.Conflict,
                        Error: "One of the news organisations is being indexed. Nothing was moved; retry in a few minutes")
                    {
                        Retryable = true
                    };
                }

                leasesByOrg.Add(lease);
            }
        }
        catch
        {
            foreach (var held in leasesByOrg)
            {
                await held.DisposeAsync();
            }

            throw;
        }

        await using var coordinator = new ReleaseLeases(leasesByOrg);
        var moved = new List<Guid>();
        foreach (var report in toClear)
        {
            report.SetNewsShowProperties(null);
            await newsReportRepository.Save(report);
            moved.Add(report.Id);
        }

        logger.LogInformation("Cleared the news show of {count} news report(s); {alreadyMoved} already had none.", moved.Count, alreadyMoved.Count);
        return new NewsReportNewsShowMoveResult(
            NewsReportNewsShowMoveStatus.Accepted, MovedReportIds: moved, AlreadyMovedReportIds: alreadyMoved);
    }

    private sealed class ReleaseLeases(IReadOnlyList<IAsyncDisposable> leases) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            foreach (var lease in leases)
            {
                await lease.DisposeAsync();
            }
        }
    }

    private static (List<Guid> NotFound, List<Guid> Conflicts, List<Guid> AlreadyMoved, List<NewsReport> SameOrg, List<NewsReport> CrossOrg) Classify(
        IReadOnlyList<Guid> requestedIds,
        IReadOnlyDictionary<Guid, List<NewsReport>> reports,
        HashSet<Guid> others,
        NewsShow show)
    {
        var notFound = new List<Guid>();
        var conflicts = new List<Guid>();
        var alreadyMoved = new List<Guid>();
        var sameOrg = new List<NewsReport>();
        var crossOrg = new List<NewsReport>();
        foreach (var id in requestedIds)
        {
            var copies = reports.GetValueOrDefault(id) ?? [];
            if (others.Contains(id))
            {
                conflicts.Add(id);
            }
            else if (copies.Count == 0)
            {
                notFound.Add(id);
            }
            else if (copies.Any(report => report.NewsShowId == show.Id && report.NewsOrganisationId == show.NewsOrganisationId))
            {
                alreadyMoved.Add(id);
            }
            else if (copies.Any(report => report.NewsOrganisationId == show.NewsOrganisationId))
            {
                sameOrg.Add(copies.First(report => report.NewsOrganisationId == show.NewsOrganisationId));
            }
            else
            {
                crossOrg.Add(copies[0]);
            }
        }

        return (notFound, conflicts, alreadyMoved, sameOrg, crossOrg);
    }

    private async Task<List<Guid>> DuplicateVideosInTargetShow(
        NewsShow show,
        IReadOnlyList<NewsReport> toMove,
        CancellationToken cancellationToken)
    {
        var videoIds = toMove
            .Select(report => report.YouTubeId)
            .OfType<string>()
            .Distinct()
            .ToList();
        if (videoIds.Count == 0)
        {
            return [];
        }

        var inShow = new List<(string YouTubeId, Guid Id)>();
        foreach (var chunk in videoIds.Chunk(LookupChunkSize))
        {
            var chunkIds = chunk.ToList();
            await foreach (var existing in newsReportRepository
                               .GetByNewsOrganisationId(
                                   show.NewsOrganisationId,
                                   report => report.NewsShowId == show.Id && chunkIds.Contains(report.YouTubeId!))
                               .WithCancellation(cancellationToken))
            {
                if (existing.YouTubeId is { } videoId)
                {
                    inShow.Add((videoId, existing.Id));
                }
            }
        }

        return toMove
            .Where(report => report.YouTubeId is { } videoId &&
                             inShow.Any(existing => existing.YouTubeId == videoId && existing.Id != report.Id))
            .Select(report => report.Id)
            .ToList();
    }

    private async Task<Dictionary<Guid, List<NewsReport>>> FindReports(
        IReadOnlyList<Guid> ids, CancellationToken cancellationToken)
    {
        var found = new Dictionary<Guid, List<NewsReport>>();
        foreach (var chunk in ids.Chunk(LookupChunkSize))
        {
            var chunkIds = chunk.ToList();
            await foreach (var report in newsReportRepository.GetAllBy(
                               item => chunkIds.Contains(item.Id)).WithCancellation(cancellationToken))
            {
                if (!found.TryGetValue(report.Id, out var copies))
                {
                    found[report.Id] = copies = [];
                }

                copies.Add(report);
            }
        }

        return found;
    }

    private async Task<HashSet<Guid>> FindOtherPlayables(
        IReadOnlyList<Guid> ids, CancellationToken cancellationToken)
    {
        var others = new HashSet<Guid>();
        foreach (var chunk in ids.Chunk(LookupChunkSize))
        {
            var chunkIds = chunk.ToList();
            await foreach (var tvEpisode in tvShowEpisodeRepository.GetAllBy(
                               item => chunkIds.Contains(item.Id)).WithCancellation(cancellationToken))
            {
                others.Add(tvEpisode.Id);
            }

            await foreach (var film in filmRepository.GetAllBy(
                               item => chunkIds.Contains(item.Id)).WithCancellation(cancellationToken))
            {
                others.Add(film.Id);
            }
        }

        return others;
    }

    private Task<ParentIndexingLease?> TryLease(Guid parentId) =>
        ParentIndexingLease.TryStart(
            indexingLockStore,
            timeProvider,
            parentId,
            CatalogueParentsUpdater.IndexingLockStaleAfter,
            NewsReportOrganisationMoveService.LockHeartbeatInterval,
            LockSource,
            logger);

    private NewsReportNewsShowMoveResult Busy(Guid showId, NewsShow show)
    {
        logger.LogWarning(
            "{method}: News show '{showId}' or its organisation is being indexed; move refused, nothing written.",
            nameof(MoveAsync), showId);
        return new NewsReportNewsShowMoveResult(
            NewsReportNewsShowMoveStatus.Conflict, showId, show.Name.Trim(), [], [],
            Error: "The news show or its organisation is being indexed. Nothing was moved; retry in a few minutes")
        {
            Retryable = true
        };
    }

    private async Task RaiseLatestReleased(NewsShow show, IEnumerable<NewsReport> moved)
    {
        var released = moved.Select(report => report.ReleaseSort).DefaultIfEmpty().Max();
        if (released == default || (show.LatestReleased is { } latest && latest >= released))
        {
            return;
        }

        try
        {
            if (!await newsShowRepository.RaiseLatestReleased(show.Id, released))
            {
                logger.LogWarning("{method}: News show '{showId}' was not found to patch latestReleased.",
                    nameof(RaiseLatestReleased), show.Id);
            }
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "{method}: latestReleased patch failed for news show '{showId}'.",
                nameof(RaiseLatestReleased), show.Id);
        }
    }

    private static NewsReportNewsShowMoveResult? Validate(NewsReportNewsShowMoveCommand command)
    {
        if (command.ReportIds is null || command.ReportIds.Count == 0)
        {
            return new NewsReportNewsShowMoveResult(
                NewsReportNewsShowMoveStatus.BadRequest, Error: "reportIds cannot be empty");
        }

        if (command.ReportIds.Any(id => id == Guid.Empty))
        {
            return new NewsReportNewsShowMoveResult(
                NewsReportNewsShowMoveStatus.BadRequest, Error: "reportIds cannot contain an empty id");
        }

        if (command.ReportIds.Distinct().Count() > NewsReportNewsShowMoveLimits.MaxReportsPerRequest)
        {
            return new NewsReportNewsShowMoveResult(
                NewsReportNewsShowMoveStatus.BadRequest,
                Error: $"At most {NewsReportNewsShowMoveLimits.MaxReportsPerRequest} report ids per request. Send the rest in another request");
        }

        return null;
    }
}
