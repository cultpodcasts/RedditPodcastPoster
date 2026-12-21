using System.Collections.Concurrent;
using Api.Models;
using Microsoft.Extensions.Logging;
using Api.Services.Catalogue;
using RedditPodcastPoster.EntitySearchIndexer;
using RedditPodcastPoster.EntitySearchIndexer.D1Search;
using RedditPodcastPoster.EntitySearchIndexer.Extensions;
using RedditPodcastPoster.EntitySearchIndexer.Services;
using RedditPodcastPoster.Models.News;
using RedditPodcastPoster.Persistence.Abstractions;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using RedditPodcastPoster.PodcastServices.Updaters;

namespace Api.Services.News;

/// <summary>
/// Moves news reports onto a news show or to the desk (clears the show), keeping their ids (#1644). A report's
/// Cosmos partition is its news organisation, so:
/// <list type="number">
/// <item>Reports already in the show's organisation are a field patch (<c>newsShowId</c> /
/// <c>newsShowName</c>): re-project and save in place (and sync search if removal eligibility or
/// <c>publisherSearchTerms</c> changed).</item>
/// <item>Reports from another organisation move organisations first, via
/// <see cref="INewsReportOrganisationMoveService"/> (which saves into the target partition, swaps search, deletes
/// the source rows and drops short links), then carry the show's fields on the target copy.</item>
/// </list>
/// Clearing the show (no target) clears the show pair and re-applies each report's owning
/// <see cref="NewsOrganisation"/> projection, syncing search when eligibility or search terms changed.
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
    IPlayableSearchDocumentSwap searchSwap,
    ID1SearchSyncClient d1SearchSync,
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

            if (command.TargetNewsShowId is null)
            {
                return await ClearShow(requestedIds, cancellationToken);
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

            // Re-read and classify under both leases before any cross-org writes so concurrent indexer passes or
            // edits cannot slip in between validation and persistence.
            show = await newsShowRepository.GetNewsShow(command.TargetNewsShowId.Value);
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

            targetOrg = await newsOrganisationRepository.GetNewsOrganisation(show.NewsOrganisationId);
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

            var reports = await FindReports(requestedIds, cancellationToken);
            var others = await FindOtherPlayables(requestedIds, cancellationToken);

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
                        : "Some report ids are a TV episode, a film, or share a YouTube video with another report in the target show or batch. Nothing was moved");
            }

            // Cross-organisation reports: move organisations first (target org lease is already held here; that
            // service leases the source organisation, swaps search, deletes source rows and drops short links).
            var movedAcross = new List<Guid>();
            foreach (var group in crossOrg.GroupBy(report => report.NewsOrganisationId))
            {
                var move = await organisationMoveService.MoveAsync(
                    new NewsReportOrganisationMoveCommand(
                        group.Key,
                        show.NewsOrganisationId,
                        group.Select(report => report.Id).ToList(),
                        false,
                        TargetLeaseHeld: true),
                    cancellationToken);
                if (move.Status != NewsReportOrganisationMoveStatus.Accepted)
                {
                    if (movedAcross.Count == 0 && move.Status == NewsReportOrganisationMoveStatus.Conflict)
                    {
                        logger.LogWarning(
                            "{method}: Organisation move for news show '{showId}' was refused with conflict (retryable={retryable}). Nothing written.",
                            nameof(MoveAsync), show.Id, move.Retryable);
                        return new NewsReportNewsShowMoveResult(
                            NewsReportNewsShowMoveStatus.Conflict,
                            show.Id,
                            show.Name.Trim(),
                            [],
                            alreadyMoved,
                            move.NotFoundReportIds,
                            move.ConflictReportIds,
                            Error: move.Error ?? "One of the news organisations is being indexed. Nothing was moved; retry in a few minutes")
                        {
                            Retryable = move.Retryable
                        };
                    }

                    logger.LogError(
                        "{method}: Organisation move of {count} report(s) from news organisation '{sourceId}' to '{targetId}' failed. Re-send to resume.",
                        nameof(MoveAsync), group.Count(), group.Key, show.NewsOrganisationId);
                    return new NewsReportNewsShowMoveResult(
                        NewsReportNewsShowMoveStatus.Failed, show.Id, show.Name.Trim(), movedAcross, alreadyMoved,
                        Error: move.Error ?? "The organisation move did not finish. Reports not yet moved are still in the source; re-send to resume");
                }

                movedAcross.AddRange(move.MovedReportIds ?? []);
            }

            var toAttach = new List<NewsReport>();
            var searchSyncCandidates = new List<(NewsReport Report, bool WasExcluded, string? PreviousSearchTerms)>();
            foreach (var candidate in sameOrg)
            {
                var liveSameOrg = crossOrg.Count > 0
                    ? await newsReportRepository.GetNewsReport(show.NewsOrganisationId, candidate.Id)
                    : candidate;
                if (liveSameOrg is null)
                {
                    logger.LogError(
                        "{method}: Same-organisation news report '{reportId}' disappeared before attaching to news show '{showId}'.",
                        nameof(MoveAsync), candidate.Id, show.Id);
                    return new NewsReportNewsShowMoveResult(
                        NewsReportNewsShowMoveStatus.Failed, show.Id, show.Name.Trim(), movedAcross, alreadyMoved,
                        Error: "A news report changed concurrently before attaching to the show; re-send to resume");
                }

                if (liveSameOrg.NewsShowId == show.Id)
                {
                    alreadyMoved.Add(liveSameOrg.Id);
                    continue;
                }

                var wasExcluded = CataloguePlayableSearchIndexEligibility.ShouldExcludeFromSearch(liveSameOrg);
                var previousSearchTerms = liveSameOrg.PublisherSearchTerms;
                toAttach.Add(liveSameOrg);
                searchSyncCandidates.Add((liveSameOrg, wasExcluded, previousSearchTerms));
            }

            foreach (var id in movedAcross)
            {
                var targetCopy = await newsReportRepository.GetNewsReport(show.NewsOrganisationId, id);
                if (targetCopy is not null)
                {
                    var wasExcluded = CataloguePlayableSearchIndexEligibility.ShouldExcludeFromSearch(
                        targetOrg, null, targetCopy);
                    var previousSearchTerms = targetCopy.PublisherSearchTerms;
                    toAttach.Add(targetCopy);
                    searchSyncCandidates.Add((targetCopy, wasExcluded, previousSearchTerms));
                }
            }

            var targetOrgRemoved = targetOrg.IsRemoved();
            foreach (var report in toAttach)
            {
                report.SetNewsShowProperties(show, targetOrgRemoved);
            }

            await SaveReports(toAttach);
            var moved = toAttach.Select(report => report.Id).ToList();

            // The Azure swap below runs only when eligibility or search terms changed, so a show-only move would
            // otherwise reach D1 only through the hourly change feed (#1875).
            await MirrorD1(_ => targetOrg, _ => show, toAttach);

            // Same-org reports rescued from a removed show (or whose search terms changed) need search refreshed;
            // cross-org reports already had SwapSearch run by organisationMoveService.
            var searchChanged = searchSyncCandidates
                .Where(item =>
                {
                    var nowExcluded = CataloguePlayableSearchIndexEligibility.ShouldExcludeFromSearch(
                        targetOrg, show, item.Report);
                    return item.WasExcluded != nowExcluded ||
                           (!nowExcluded && !string.Equals(
                               item.PreviousSearchTerms, item.Report.PublisherSearchTerms, StringComparison.Ordinal));
                })
                .Select(item => item.Report)
                .ToList();
            if (searchChanged.Count > 0 && !await SwapSearch(_ => targetOrg, _ => show, searchChanged, cancellationToken))
            {
                logger.LogError(
                    "{method}: Search sync failed after attaching {count} report(s) to news show '{showId}'.",
                    nameof(MoveAsync), searchChanged.Count, show.Id);
                return new NewsReportNewsShowMoveResult(
                    NewsReportNewsShowMoveStatus.Failed, show.Id, show.Name.Trim(), moved, alreadyMoved,
                    Error: "Reports attached to the show, but search sync failed; re-send or re-index search");
            }

            await RaiseLatestReleased(show, toAttach);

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
        CancellationToken cancellationToken)
    {
        var reports = await FindReports(requestedIds, cancellationToken);
        var others = await FindOtherPlayables(requestedIds, cancellationToken);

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

        if (toClear.Count == 0)
        {
            return new NewsReportNewsShowMoveResult(
                NewsReportNewsShowMoveStatus.Accepted, MovedReportIds: [], AlreadyMovedReportIds: alreadyMoved);
        }

        var leasesByOrg = new List<IAsyncDisposable>();
        try
        {
            var leaseTargets = toClear
                .SelectMany(report => report.NewsShowId is { } showId
                    ? new[] { report.NewsOrganisationId, showId }
                    : [report.NewsOrganisationId])
                .Distinct()
                .OrderBy(id => id);
            foreach (var parentId in leaseTargets)
            {
                var lease = await TryLease(parentId);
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

        // Re-read reports and owning organisations under the leases before any write.
        var recheckNotFound = new List<Guid>();
        var liveToClear = new List<NewsReport>();
        foreach (var item in toClear)
        {
            var live = await newsReportRepository.GetNewsReport(item.NewsOrganisationId, item.Id);
            if (live is null)
            {
                recheckNotFound.Add(item.Id);
            }
            else if (live.NewsShowId is null)
            {
                alreadyMoved.Add(live.Id);
            }
            else
            {
                liveToClear.Add(live);
            }
        }

        if (recheckNotFound.Count > 0)
        {
            return new NewsReportNewsShowMoveResult(
                NewsReportNewsShowMoveStatus.NotFound,
                AlreadyMovedReportIds: alreadyMoved,
                NotFoundReportIds: recheckNotFound,
                Error: "Some report ids are no longer news reports. Nothing was moved");
        }

        if (liveToClear.Count == 0)
        {
            return new NewsReportNewsShowMoveResult(
                NewsReportNewsShowMoveStatus.Accepted, MovedReportIds: [], AlreadyMovedReportIds: alreadyMoved);
        }

        var orgsById = new Dictionary<Guid, NewsOrganisation>();
        foreach (var orgId in liveToClear.Select(report => report.NewsOrganisationId).Distinct())
        {
            var org = await newsOrganisationRepository.GetNewsOrganisation(orgId);
            if (org is null)
            {
                return new NewsReportNewsShowMoveResult(
                    NewsReportNewsShowMoveStatus.NotFound,
                    AlreadyMovedReportIds: alreadyMoved,
                    Error: $"News organisation '{orgId}' not found. Nothing was moved");
            }

            orgsById[orgId] = org;
        }

        var syncNeeded = new List<NewsReport>();
        foreach (var report in liveToClear)
        {
            var org = orgsById[report.NewsOrganisationId];
            var wasExcluded = CataloguePlayableSearchIndexEligibility.ShouldExcludeFromSearch(report);
            var previousSearchTerms = report.PublisherSearchTerms;
            report.SetNewsShowProperties(null);
            report.SetNewsOrganisationProperties(org);
            var nowExcluded = CataloguePlayableSearchIndexEligibility.ShouldExcludeFromSearch(org, report);
            if (wasExcluded != nowExcluded ||
                (!nowExcluded && !string.Equals(
                    previousSearchTerms, report.PublisherSearchTerms, StringComparison.Ordinal)))
            {
                syncNeeded.Add(report);
            }
        }

        await SaveReports(liveToClear);
        var moved = liveToClear.Select(report => report.Id).ToList();
        await MirrorD1(report => orgsById[report.NewsOrganisationId], _ => null, liveToClear);

        if (syncNeeded.Count > 0 && !await SwapSearch(report => orgsById[report.NewsOrganisationId], _ => null, syncNeeded, cancellationToken))
        {
            logger.LogError(
                "{method}: Search sync failed clearing the news show on {count} report(s).",
                nameof(ClearShow), syncNeeded.Count);
            return new NewsReportNewsShowMoveResult(
                NewsReportNewsShowMoveStatus.Failed,
                MovedReportIds: moved,
                AlreadyMovedReportIds: alreadyMoved,
                Error: "Reports were cleared to the desk, but search sync failed; re-send or re-index search");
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
        var duplicateInBatch = toMove
            .Where(report => !string.IsNullOrWhiteSpace(report.YouTubeId))
            .GroupBy(report => report.YouTubeId!, StringComparer.Ordinal)
            .Where(group => group.Count() > 1)
            .SelectMany(group => group.Select(report => report.Id))
            .ToHashSet();

        var videoIds = toMove
            .Select(report => report.YouTubeId)
            .OfType<string>()
            .Where(videoId => !string.IsNullOrWhiteSpace(videoId))
            .Distinct(StringComparer.Ordinal)
            .ToList();
        if (videoIds.Count == 0)
        {
            return [.. duplicateInBatch];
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
            .Where(report =>
                duplicateInBatch.Contains(report.Id) ||
                (report.YouTubeId is { } videoId &&
                 inShow.Any(existing => existing.YouTubeId == videoId && existing.Id != report.Id)))
            .Select(report => report.Id)
            .Distinct()
            .ToList();
    }

    private async Task SaveReports(IReadOnlyList<NewsReport> reports)
    {
        if (reports.Count == 0)
        {
            return;
        }

        await Parallel.ForEachAsync(
            reports,
            new ParallelOptions { MaxDegreeOfParallelism = CatalogueBulkWrite.Parallelism },
            async (report, _) => await CatalogueBulkWrite.RetryThrottled(() => newsReportRepository.Save(report)));
    }

    /// <summary>
    /// D1 mirror of the move (#1875): an eligible report is upserted with its show fields (null when the show is
    /// cleared), an excluded one is deleted. Never fails the move.
    /// </summary>
    private async Task MirrorD1(
        Func<NewsReport, NewsOrganisation> organisationFor,
        Func<NewsReport, NewsShow?> showFor,
        IReadOnlyList<NewsReport> reports)
    {
        var excluded = reports
            .Where(report => CataloguePlayableSearchIndexEligibility.ShouldExcludeFromSearch(
                organisationFor(report), showFor(report), report))
            .ToList();
        var documents = reports.Except(excluded).Select(D1SearchDocuments.For).ToList();
        await CatalogueD1Mirror.UpsertAsync(d1SearchSync, logger, nameof(MirrorD1), documents);
        await CatalogueD1Mirror.DeleteAsync(d1SearchSync, logger, nameof(MirrorD1), excluded.Select(r => r.Id).ToList());
    }

    private async Task<bool> SwapSearch(
        Func<NewsReport, NewsOrganisation> organisationFor,
        Func<NewsReport, NewsShow?> showFor,
        IReadOnlyList<NewsReport> reports,
        CancellationToken cancellationToken)
    {
        var excluded = reports
            .Where(report => CataloguePlayableSearchIndexEligibility.ShouldExcludeFromSearch(
                organisationFor(report), showFor(report), report))
            .Select(report => report.Id)
            .ToList();
        var documents = reports
            .Where(report => !excluded.Contains(report.Id))
            .Select(CataloguePlayableSearchDocument.For)
            .ToList();
        var uploaded = documents.Count == 0 || await searchSwap.UploadAsync(documents, cancellationToken);
        var deleted = excluded.Count == 0 || await searchSwap.DeleteAsync(excluded, cancellationToken);
        return uploaded && deleted;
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
