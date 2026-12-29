using RedditPodcastPoster.EntitySearchIndexer.D1Search;
using Api.Models;
using Api.Services.Catalogue;
using Api.Services.YouTube;
using Microsoft.Extensions.Logging;
using RedditPodcastPoster.CloudflareRedirect.Models;
using RedditPodcastPoster.CloudflareRedirect.Services;
using RedditPodcastPoster.EntitySearchIndexer;
using RedditPodcastPoster.EntitySearchIndexer.Extensions;
using RedditPodcastPoster.EntitySearchIndexer.Services;
using RedditPodcastPoster.Models.Catalogue;
using RedditPodcastPoster.Models.News;
using RedditPodcastPoster.Models.TvShows;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using RedditPodcastPoster.PodcastServices.Updaters;
using RedditPodcastPoster.UrlShortening.Services;

namespace Api.Services.News;

/// <summary>
/// Migrates one TV show and its TV episodes into a news show and news reports ("Panorama path", #1644), as
/// <see cref="CatalogueParentKindMapper.ToNewsReport(TvShowEpisode, NewsShow, bool?)"/> puts it: same playable ids, the
/// owning organisation from the show, search content kind TvShowEpisode → NewsReport. The order mirrors
/// <see cref="NewsReportTvShowMoveService"/>, so every failure stops before a TV episode row is lost:
/// <list type="number">
/// <item>Acquire the source TV show indexing lease and verify it has no trailers and its service ids / channel-wide
/// YouTube claim do not conflict with any other parent.</item>
/// <item>Create the news show under the target organisation (<see cref="INewsShowService.CreateAsync"/>: org lease,
/// name clash, file key), carrying <c>removed</c>, <c>indexRemoved</c>, <c>knownTerms</c>, and
/// <c>migratedFromTvShowId</c>. A genuine name clash refuses the whole migration with Conflict and writes nothing.</item>
/// <item>Copy the TV show's discovery <c>indexing</c> and <c>latestReleased</c> onto a newly created show (or
/// backfill only unset fields when resuming), so the hourly indexer keeps finding new playables. An existing
/// report with the episode id while the TV row exists is re-projected and reused.</item>
/// <item>Save each news report into the target organisation's partition.</item>
/// <item>Swap each eligible search document under the same id to ContentKind NewsReport and delete excluded report
/// ids from search. On failure the TV rows are kept.</item>
/// <item>Re-read each report; if one is gone (a concurrent delete), stop with the TV rows kept.</item>
/// <item>Write the Cloudflare KV redirect <c>tv/{old TV show name}</c> → <c>news/{organisation}/{show}</c> (#1770), so
/// the old <c>/tv/...</c> URLs reach the news show. It is written before any TV row is deleted: a failed write returns
/// Failed with the TV rows kept, so a re-send resumes (a delete first would leave nothing to resume). The write is an
/// idempotent KV put of the same value. A redirect that would loop is refused before anything is created.</item>
/// <item>Repoint every earlier <c>tv/*</c> rename key whose value is the old TV show name to the same news value
/// (#1774), so <c>tv/A</c> → <c>B</c> becomes <c>tv/A</c> → <c>news/{organisation}/{show}</c>, one hop for the list and
/// item URLs. Also before any TV row is deleted; a failure returns Failed with the TV rows kept, and a re-run writes
/// nothing more.</item>
/// <item>Delete each TV episode row, then the TV show document (best effort).</item>
/// <item>Delete short-link records for the migrated reports (best effort).</item>
/// </list>
/// Re-sending resumes reliably even with zero episodes or after a pre-report failure. Neither the TV show's file
/// key nor its name route is kept: the news show has its own.
/// </summary>
public class TvShowNewsShowMoveService(
    ITvShowRepository tvShowRepository,
    ITvShowEpisodeRepository tvShowEpisodeRepository,
    INewsOrganisationRepository newsOrganisationRepository,
    INewsShowRepository newsShowRepository,
    INewsReportRepository newsReportRepository,
    IFilmRepository filmRepository,
    INewsShowService newsShowService,
    IServiceIdsUniqueness serviceIdsUniqueness,
    IChannelWideYouTubeClaimGuard channelWideYouTubeClaimGuard,
    IPlayableSearchDocumentSwap searchSwap,
    ID1SearchSyncClient d1SearchSync,
    IShortnerService shortnerService,
    IParentIndexingLockStore indexingLockStore,
    IRedirectService redirectService,
    TimeProvider timeProvider,
    ILogger<TvShowNewsShowMoveService> logger) : ITvShowNewsShowMoveService
{
    public const string LockSource = "TvShowNewsShowMove";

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

        await using var showLease = await ParentIndexingLease.TryStart(
            indexingLockStore,
            timeProvider,
            show.Id,
            CatalogueParentsUpdater.IndexingLockStaleAfter,
            NewsReportOrganisationMoveService.LockHeartbeatInterval,
            LockSource,
            logger);
        if (showLease is null)
        {
            logger.LogWarning(
                "{method}: TV show '{tvShowId}' is being indexed; move refused, nothing written.",
                nameof(MoveAsync), show.Id);
            return new TvShowNewsShowMoveResult(
                TvShowNewsShowMoveStatus.Conflict,
                show.Id,
                Error: "The TV show is being indexed. Nothing was moved; retry in a few minutes")
            {
                Retryable = true
            };
        }

        try
        {
            // Re-read the TV show under its lease so concurrent indexing / edits cannot slip in.
            show = await tvShowRepository.GetTvShow(command.TvShowId);
            if (show is null)
            {
                return new TvShowNewsShowMoveResult(TvShowNewsShowMoveStatus.NotFound, Error: "TV show not found");
            }

            if (show.Trailers is { Count: > 0 })
            {
                logger.LogWarning(
                    "{method}: Refused migrating TV show '{tvShowId}' because it still has {count} trailer(s).",
                    nameof(MoveAsync), show.Id, show.Trailers.Count);
                return new TvShowNewsShowMoveResult(
                    TvShowNewsShowMoveStatus.Conflict,
                    show.Id,
                    Error: "The TV show has trailers; finish or drop them before moving to a news show");
            }

            // A news show has nowhere to hold watch links, so the move would drop them (RPP #1895).
            if (show.Services is { Count: > 0 })
            {
                logger.LogWarning(
                    "{method}: Refused migrating TV show '{tvShowId}' because it still has watch links.",
                    nameof(MoveAsync), show.Id);
                return new TvShowNewsShowMoveResult(
                    TvShowNewsShowMoveStatus.Conflict,
                    show.Id,
                    Error: "The TV show has watch links; remove them before moving to a news show");
            }

            organisation = await newsOrganisationRepository.GetNewsOrganisation(command.NewsOrganisationId);
            if (organisation is null)
            {
                return new TvShowNewsShowMoveResult(TvShowNewsShowMoveStatus.NotFound, Error: "News organisation not found");
            }

            if (organisation.Removed == true)
            {
                return new TvShowNewsShowMoveResult(
                    TvShowNewsShowMoveStatus.BadRequest, Error: "A removed news organisation cannot take a news show");
            }

            // Loaded up front under the lease so a re-send can tell an interrupted move from a genuine name clash.
            var episodes = new List<TvShowEpisode>();
            await foreach (var episode in tvShowEpisodeRepository.GetByTvShowId(show.Id)
                               .WithCancellation(cancellationToken))
            {
                episodes.Add(episode);
            }

            var name = string.IsNullOrWhiteSpace(command.NewsShowName) ? show.Name.Trim() : command.NewsShowName.Trim();

            if (show.Indexing is { } indexing)
            {
                var excludedOwners = await ExcludedOwnerIdsForIndexingCheck(
                    organisation.Id, name, show.Id, episodes, cancellationToken);
                var serviceIdsChange = new NewsShowChangeRequest
                {
                    YouTubeChannelId = indexing.YouTubeChannelId,
                    SpotifyId = indexing.SpotifyId,
                    AppleId = indexing.AppleId
                };
                if (await serviceIdsUniqueness.FindConflict(Guid.Empty, serviceIdsChange, excludedOwners) is
                    { } idConflict)
                {
                    logger.LogWarning("{method}: {message}", nameof(MoveAsync), idConflict.Message);
                    return new TvShowNewsShowMoveResult(
                        TvShowNewsShowMoveStatus.Conflict, show.Id, Error: idConflict.Message);
                }

                if (await channelWideYouTubeClaimGuard.Check(
                        Guid.Empty,
                        ChannelWideYouTubeClaimKind.NewsShow,
                        indexing.YouTubeChannelId,
                        indexing.YouTubePlaylistId,
                        show.IsRemoved(),
                        excludedOwners,
                        cancellationToken) is { } claimConflict)
                {
                    logger.LogWarning("{method}: {message}", nameof(MoveAsync), claimConflict.Message);
                    return new TvShowNewsShowMoveResult(
                        TvShowNewsShowMoveStatus.Conflict, show.Id, Error: claimConflict.Message);
                }
            }

            if (organisation.Name.Contains('/') || name.Contains('/') || show.Name.Contains('/'))
            {
                return new TvShowNewsShowMoveResult(
                    TvShowNewsShowMoveStatus.BadRequest,
                    show.Id,
                    Error: "The TV show, news organisation and news show names cannot contain '/': the redirect key tv/{old} and the site's /news/{organisation}/{show} route cannot address them");
            }

            var plannedRedirect = CatalogueRedirect.TvShowToNewsShow(show.Name, organisation.Name.Trim(), name);
            if (!await redirectService.IsCatalogueRedirectSafe(plannedRedirect))
            {
                logger.LogWarning(
                    "{method}: Redirect '{key}' -> '{value}' would loop; move refused, nothing written.",
                    nameof(MoveAsync), plannedRedirect.Key, plannedRedirect.NewName);
                return new TvShowNewsShowMoveResult(
                    TvShowNewsShowMoveStatus.Conflict,
                    show.Id,
                    Error: $"A redirect already starts at '{plannedRedirect.NewKey}'. Nothing was moved");
            }

            var created = await newsShowService.CreateAsync(
                new NewsShowCreateCommand
                {
                    Name = name,
                    NewsOrganisationId = organisation.Id,
                    Description = show.Description,
                    Language = show.Language,
                    SearchTerms = show.SearchTerms,
                    Publisher = show.PublisherName,
                    Removed = show.Removed,
                    IndexRemoved = show.IndexRemoved,
                    KnownTerms = show.KnownTerms?.ToArray(),
                    MigratedFromTvShowId = show.Id
                },
                cancellationToken);
            NewsShow? newsShow = null;
            var resumed = false;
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
                     await FindInterruptedMoveShow(existingShowId, show.Id, episodes, cancellationToken) is { } interrupted)
            {
                logger.LogWarning(
                    "{method}: News show '{showId}' already exists for interrupted migration from TV show '{tvShowId}'; resuming the move.",
                    nameof(MoveAsync), interrupted.Id, show.Id);
                newsShow = interrupted;
                resumed = true;
            }

            if (newsShow is null)
            {
                return created.Status switch
                {
                    NewsShowCreateStatus.Conflict => new TvShowNewsShowMoveResult(
                        TvShowNewsShowMoveStatus.Conflict, Error: "A news show with this name already exists"),
                    NewsShowCreateStatus.RedirectConflict => new TvShowNewsShowMoveResult(
                        TvShowNewsShowMoveStatus.Conflict,
                        Error: created.Error ?? "The news show name is a live redirect source"),
                    NewsShowCreateStatus.RedirectCheckUnavailable => new TvShowNewsShowMoveResult(
                        TvShowNewsShowMoveStatus.Conflict,
                        Error: created.Error ?? "The redirect store could not be checked. Nothing was moved; retry shortly")
                    {
                        Retryable = true
                    },
                    NewsShowCreateStatus.OrganisationNotFound => new TvShowNewsShowMoveResult(
                        TvShowNewsShowMoveStatus.NotFound, Error: "News organisation not found"),
                    NewsShowCreateStatus.Busy => new TvShowNewsShowMoveResult(
                        TvShowNewsShowMoveStatus.Conflict,
                        Error: "The news organisation is being indexed. Nothing was moved; retry in a few minutes")
                    {
                        Retryable = true
                    },
                    _ => new TvShowNewsShowMoveResult(
                        TvShowNewsShowMoveStatus.Failed, Error: created.Error ?? "The news show could not be created")
                };
            }

            if (!resumed)
            {
                // Keep the TV show's discovery settings, latestReleased, and suppression flags on the new show.
                newsShow.Indexing = show.Indexing;
                newsShow.LatestReleased = show.LatestReleased;
                newsShow.Removed = show.Removed;
                newsShow.IndexRemoved = show.IndexRemoved;
                newsShow.KnownTerms = show.KnownTerms?.ToArray();
                newsShow.MigratedFromTvShowId = show.Id;
                await newsShowRepository.Save(newsShow);
            }
            else
            {
                // On resume, only backfill unset migration fields so an edited/configured show indexing is never clobbered.
                var showNeedsSave = false;
                if (newsShow.Indexing is null && show.Indexing is not null)
                {
                    newsShow.Indexing = show.Indexing;
                    showNeedsSave = true;
                }

                if (newsShow.LatestReleased is null && show.LatestReleased is not null)
                {
                    newsShow.LatestReleased = show.LatestReleased;
                    showNeedsSave = true;
                }

                if (newsShow.MigratedFromTvShowId is null)
                {
                    newsShow.MigratedFromTvShowId = show.Id;
                    showNeedsSave = true;
                }

                if (newsShow.Removed is null && show.Removed is not null)
                {
                    newsShow.Removed = show.Removed;
                    showNeedsSave = true;
                }

                if (newsShow.IndexRemoved is null && show.IndexRemoved is not null)
                {
                    newsShow.IndexRemoved = show.IndexRemoved;
                    showNeedsSave = true;
                }

                if (newsShow.KnownTerms is null && show.KnownTerms is { Length: > 0 })
                {
                    newsShow.KnownTerms = show.KnownTerms.ToArray();
                    showNeedsSave = true;
                }

                if (showNeedsSave)
                {
                    await newsShowRepository.Save(newsShow);
                }
            }

            var reports = new List<NewsReport>();
            var reportsToSave = new List<NewsReport>();
            foreach (var episode in episodes)
            {
                var existingReport = await newsReportRepository.GetNewsReport(organisation.Id, episode.Id);
                if (existingReport is not null)
                {
                    logger.LogWarning(
                        "{method}: News report '{reportId}' already exists in news organisation '{orgId}' while TV episode still in TV show '{tvShowId}'; resuming the move.",
                        nameof(MoveAsync), episode.Id, organisation.Id, show.Id);
                    var orgChanged = existingReport.SetNewsOrganisationProperties(organisation).Updated;
                    var showChanged = existingReport.SetNewsShowProperties(newsShow, organisation.Removed).Updated;
                    if (orgChanged || showChanged)
                    {
                        reportsToSave.Add(existingReport);
                    }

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

                var report = CatalogueParentKindMapper.ToNewsReport(episode, newsShow, organisation.Removed);
                PlayableAuditCarry.Carry(episode, report);
                reports.Add(report);
                reportsToSave.Add(report);
            }

            if (reportsToSave.Count > 0)
            {
                await newsReportRepository.Save(reportsToSave);
            }

            var excludedIds = reports
                .Where(report => CataloguePlayableSearchIndexEligibility.ShouldExcludeFromSearch(
                    organisation, newsShow, report))
                .Select(report => report.Id)
                .ToList();
            var documents = reports
                .Where(report => !excludedIds.Contains(report.Id))
                .Select(CataloguePlayableSearchDocument.For)
                .ToList();
            var uploaded = documents.Count == 0 || await searchSwap.UploadAsync(documents, cancellationToken);
            var deleted = excludedIds.Count == 0 || await searchSwap.DeleteAsync(excludedIds, cancellationToken);
            await CatalogueD1Mirror.UpsertAsync(d1SearchSync, logger, "SwapSearch",
                reports.Where(report => !excludedIds.Contains(report.Id)).Select(D1SearchDocuments.For).ToList());
            await CatalogueD1Mirror.DeleteAsync(d1SearchSync, logger, "SwapSearch", excludedIds);
            if (!uploaded || !deleted)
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

            // The redirect uses the saved show's name (a resumed show keeps its own); written before any TV row is deleted.
            var redirect = CatalogueRedirect.TvShowToNewsShow(show.Name, organisation.Name.Trim(), newsShow.Name.Trim());
            if (!await TryWriteRedirect(redirect))
            {
                return new TvShowNewsShowMoveResult(
                    TvShowNewsShowMoveStatus.Failed,
                    Error: "The tv redirect could not be written. TV show rows kept; re-send to resume");
            }

            // A chain tv/A -> {old name} would be two hops (and its item URLs 404): repoint it at the news value (#1774).
            if (!await TryRepointChain(redirect))
            {
                return new TvShowNewsShowMoveResult(
                    TvShowNewsShowMoveStatus.Failed,
                    Error: "The earlier tv redirects could not be repointed. TV show rows kept; re-send to resume");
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
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "{method}: Failed to migrate TV show '{tvShowId}' to a news show.",
                nameof(MoveAsync), command.TvShowId);
            return new TvShowNewsShowMoveResult(TvShowNewsShowMoveStatus.Failed, command.TvShowId);
        }
    }

    private async Task<bool> TryWriteRedirect(CatalogueRedirect redirect)
    {
        try
        {
            if (await redirectService.CreateCatalogueRedirect(redirect))
            {
                return true;
            }

            logger.LogError(
                "{method}: Redirect '{key}' -> '{value}' was refused as unsafe. TV rows kept.",
                nameof(MoveAsync), redirect.Key, redirect.NewName);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "{method}: Failed to write redirect '{key}' -> '{value}'. TV rows kept.",
                nameof(MoveAsync), redirect.Key, redirect.NewName);
        }

        return false;
    }

    private async Task<bool> TryRepointChain(CatalogueRedirect redirect)
    {
        try
        {
            await redirectService.RepointTvRedirects(redirect);
            return true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "{method}: Failed to repoint tv redirects that point at '{oldName}'. TV rows kept.",
                nameof(MoveAsync), redirect.OldName);
            return false;
        }
    }

    private async Task<HashSet<Guid>> ExcludedOwnerIdsForIndexingCheck(
        Guid organisationId,
        string targetShowName,
        Guid tvShowId,
        IReadOnlyList<TvShowEpisode> episodes,
        CancellationToken cancellationToken)
    {
        var excluded = new HashSet<Guid> { tvShowId };
        var orgShows = newsShowRepository.GetByNewsOrganisationId(organisationId);
        if (orgShows is not null)
        {
            await foreach (var candidate in orgShows.WithCancellation(cancellationToken))
            {
                if (candidate.MigratedFromTvShowId == tvShowId ||
                    (candidate.MigratedFromTvShowId is null &&
                     string.Equals(candidate.Name.Trim(), targetShowName, StringComparison.OrdinalIgnoreCase) &&
                     await HasMigratedEpisodeReport(candidate, episodes, cancellationToken)))
                {
                    excluded.Add(candidate.Id);
                }
            }
        }

        return excluded;
    }

    /// <summary>
    /// The show <paramref name="newsShowId"/> is the interrupted move of the same migration when its
    /// <see cref="NewsShow.MigratedFromTvShowId"/> matches <paramref name="tvShowId"/> (covering empty-episode shows
    /// and pre-report failures), or — for pre-field interrupted shows — when it already carries a news report with
    /// one of the TV show's episode ids.
    /// </summary>
    private async Task<NewsShow?> FindInterruptedMoveShow(
        Guid newsShowId,
        Guid tvShowId,
        IReadOnlyList<TvShowEpisode> episodes,
        CancellationToken cancellationToken)
    {
        var candidate = await newsShowRepository.GetNewsShow(newsShowId);
        if (candidate is null)
        {
            return null;
        }

        if (candidate.MigratedFromTvShowId == tvShowId)
        {
            return candidate;
        }

        if (candidate.MigratedFromTvShowId is not null)
        {
            return null;
        }

        return await HasMigratedEpisodeReport(candidate, episodes, cancellationToken) ? candidate : null;
    }

    private async Task<bool> HasMigratedEpisodeReport(
        NewsShow candidate,
        IReadOnlyList<TvShowEpisode> episodes,
        CancellationToken cancellationToken)
    {
        if (episodes.Count == 0)
        {
            return false;
        }

        var episodeIds = episodes.Select(episode => episode.Id).ToList();
        var stream = newsReportRepository.GetByNewsOrganisationId(
            candidate.NewsOrganisationId,
            report => report.NewsShowId == candidate.Id && episodeIds.Contains(report.Id));
        if (stream is null)
        {
            return false;
        }

        await foreach (var _ in stream.WithCancellation(cancellationToken))
        {
            return true;
        }

        return false;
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
