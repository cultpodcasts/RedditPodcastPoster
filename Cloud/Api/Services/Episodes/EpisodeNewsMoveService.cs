using System.Text.Json;
using Api.Models;
using Api.Services.Catalogue;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using RedditPodcastPoster.CloudflareRedirect.Models;
using RedditPodcastPoster.Configuration.Options;
using RedditPodcastPoster.EntitySearchIndexer;
using RedditPodcastPoster.EntitySearchIndexer.D1Search;
using RedditPodcastPoster.EntitySearchIndexer.Extensions;
using RedditPodcastPoster.EntitySearchIndexer.Services;
using RedditPodcastPoster.Models.Catalogue;
using RedditPodcastPoster.Models.Cosmos;
using RedditPodcastPoster.Models.Episodes;
using RedditPodcastPoster.Models.News;
using RedditPodcastPoster.Models.Podcasts;
using RedditPodcastPoster.Persistence.Abstractions;
using RedditPodcastPoster.Persistence.Abstractions.FileKeys;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using RedditPodcastPoster.UrlShortening.Services;
using RedditPodcastPoster.UrlSubmission.Services;

namespace Api.Services.Episodes;

/// <summary>
/// Moves selected podcast episodes to a news organisation ("Move to news", #1388), as <see cref="NewsReport"/>s with the
/// same ids. Unlike the podcast kind transfer, only the named episodes move: the podcast row, its other episodes, its
/// Spotify / Apple / YouTube show ids and its file key are never changed, and the podcast is never deleted, even when
/// it is left with no episodes.
/// <para>
/// The target is an existing news organisation (by id, or by name among news organisations only, so a podcast and a
/// news organisation may share a name) or, with <c>createOrganisation</c>, a new one by name. A new organisation gets
/// a fresh id (never the podcast id), a new <c>news-</c> file key, the request's publisher (else none), and the news
/// creation defaults (bypass short-episode checking, always promote as hero) with no YouTube channel or playlist, so
/// it claims nothing a channel-scoped podcast holds.
/// </para>
/// Order, so a failure never loses an episode:
/// <list type="number">
/// <item>Check every requested id before any write: an id that is not on the podcast (and not already moved to this
/// organisation), or that is already a TV episode, a film or a news report of another organisation, refuses the whole
/// request and nothing is written.</item>
/// <item>Save a created organisation, then the news reports (<see cref="CatalogueParentKindMapper.ToNewsReport"/>:
/// services, subjects, posted / tweeted / Bluesky state, ignored and removed flags). As in the kind transfer, an
/// episode ignored only for being under the podcast's short-episode threshold is not ignored as a report
/// (<see cref="CatalogueShortEpisodeIgnore.IsLengthDerivedIgnored"/>), because a news parent bypasses that check.
/// Unlike the TV and film moves, removed episodes can be moved: they keep <c>removed</c> and their search document
/// is deleted.</item>
/// <item>Swap each search document under the same id to ContentKind NewsReport (removed reports are deleted from the
/// index instead). On failure the source episodes are kept.</item>
/// <item>Re-read the organisation and the reports; a concurrent delete keeps the source episodes. Episodes edited during
/// the move are remapped first.</item>
/// <item>Delete only the moved episode rows.</item>
/// <item>Raise the organisation's <c>latestReleased</c> with a conditional field patch (never lowered), then delete
/// the moved episodes' short-link records so the Shortner resolves them from search, as the TV and film moves do.
/// Both best effort.</item>
/// </list>
/// Re-sending resumes: a report already in the target organisation while its episode row exists is rewritten from the
/// episode; with the episode row gone, the id is reported as already moved.
/// </summary>
public class EpisodeNewsMoveService(
    IPodcastRepository podcastRepository,
    IEpisodeRepository episodeRepository,
    INewsOrganisationRepository newsOrganisationRepository,
    INewsReportRepository newsReportRepository,
    ITvShowEpisodeRepository tvShowEpisodeRepository,
    IFilmRepository filmRepository,
    IPlayableSearchDocumentSwap searchSwap,
    ID1SearchSyncClient d1SearchSync,
    IFileKeyAllocator fileKeyAllocator,
    ICatalogueNameRedirectGuard nameRedirectGuard,
    IShortnerService shortnerService,
    IOptions<PostingCriteria> postingCriteria,
    ILogger<EpisodeNewsMoveService> logger) : IEpisodeNewsMoveService
{
    private readonly TimeSpan _postingMinimumDuration = postingCriteria.Value.MinimumDuration;

    /// <summary>Most episode ids one batch request may move (one HTTP request, well inside the host timeout).</summary>
    public const int MaxEpisodesPerRequest = 500;

    private const int LookupChunkSize = EpisodeNewsMoveChecks.LookupChunkSize;

    public async Task<EpisodeNewsMoveResult> MoveAsync(
        EpisodeNewsMoveCommand command,
        CancellationToken cancellationToken)
    {
        var result = await Move(command.PodcastId, [command.EpisodeId], command.Request, cancellationToken);
        return result with { EpisodeId = command.EpisodeId };
    }

    public Task<EpisodeNewsMoveResult> MoveManyAsync(
        PodcastNewsMoveCommand command,
        CancellationToken cancellationToken)
    {
        if (command.EpisodeIds is null || command.EpisodeIds.Count == 0)
        {
            return Task.FromResult(EpisodeNewsMoveChecks.BadRequest("Give at least one episode id in episodeIds"));
        }

        if (command.EpisodeIds.Any(id => id == Guid.Empty))
        {
            return Task.FromResult(EpisodeNewsMoveChecks.BadRequest("episodeIds cannot contain an empty id"));
        }

        var ids = command.EpisodeIds.Distinct().ToList();
        if (ids.Count > MaxEpisodesPerRequest)
        {
            return Task.FromResult(EpisodeNewsMoveChecks.BadRequest(
                $"At most {MaxEpisodesPerRequest} episode ids per request. Send the rest in another request"));
        }

        return Move(command.PodcastId, ids, command.Request, cancellationToken);
    }

    private async Task<EpisodeNewsMoveResult> Move(
        Guid podcastId,
        IReadOnlyList<Guid> episodeIds,
        EpisodeNewsMoveRequest request,
        CancellationToken cancellationToken)
    {
        if (EpisodeNewsMoveChecks.Validate(request) is { } invalid)
        {
            return invalid;
        }

        NewsOrganisation? organisation = null;
        var created = false;
        // A created organisation only exists once saved; until then a failure reports neither its id nor created.
        var organisationSaved = false;
        EpisodeNewsMovePlan? plan = null;
        try
        {
            var podcast = await podcastRepository.GetPodcast(podcastId);
            if (podcast is null)
            {
                return EpisodeNewsMoveChecks.PodcastNotFound();
            }

            var resolved = await ResolveOrganisation(request, cancellationToken);
            if (resolved.Stop is not null)
            {
                return resolved.Stop;
            }

            organisation = resolved.Organisation!;
            created = resolved.Created;
            organisationSaved = !created;

            plan = await EpisodeNewsMoveChecks.Plan(
                podcast.Id, episodeIds, organisation.Id, episodeRepository, newsReportRepository,
                tvShowEpisodeRepository, filmRepository, cancellationToken);
            if (plan.NotFound.Count > 0 || plan.Conflicts.Count > 0)
            {
                logger.LogWarning(
                    "{method}: Refused moving {requested} episode(s) of podcast '{podcastId}' to news: {notFound} not on the podcast, {conflicts} already another playable. Nothing written.",
                    nameof(Move), episodeIds.Count, podcastId, plan.NotFound.Count, plan.Conflicts.Count);
                return new EpisodeNewsMoveResult(
                    plan.NotFound.Count > 0 ? EpisodeNewsMoveStatus.NotFound : EpisodeNewsMoveStatus.Conflict,
                    created ? null : organisation.Id,
                    organisation.Name,
                    CreatedOrganisation: false,
                    MovedEpisodeIds: [],
                    AlreadyMovedEpisodeIds: plan.AlreadyMoved,
                    NotFoundEpisodeIds: plan.NotFound,
                    ConflictEpisodeIds: plan.Conflicts,
                    Error: plan.Refusal);
            }

            if (plan.ToMove.Count == 0)
            {
                logger.LogInformation(
                    "{method}: All {count} episode(s) were already moved to news organisation '{organisationId}'; accepting the re-send.",
                    nameof(Move), plan.AlreadyMoved.Count, organisation.Id);
                return Accepted(organisation, created, [], plan.AlreadyMoved);
            }

            var fingerprints = plan.ToMove.ToDictionary(episode => episode.Id, Fingerprint);
            var reports = MapReports(podcast, plan.ToMove, organisation);
            var latestById = reports.ToDictionary(report => report.Id);
            if (created)
            {
                organisation.LatestReleased = reports.Max(report => report.ReleaseSort);
                await CatalogueBulkWrite.RetryThrottled(() => newsOrganisationRepository.Save(organisation));
                organisationSaved = true;
                logger.LogInformation(
                    "{method}: Created news organisation '{name}' ('{organisationId}', file key '{fileKey}') for {count} episode(s) of podcast '{podcastId}'.",
                    nameof(Move), organisation.Name, organisation.Id, organisation.FileKey, reports.Count, podcast.Id);
            }

            await SaveReports(reports);
            if (!await SwapSearch(organisation, reports, cancellationToken))
            {
                logger.LogError(
                    "{method}: Search swap failed moving {count} episode(s) of podcast '{podcastId}' to news organisation '{organisationId}'. Episode rows kept; re-send to resume.",
                    nameof(Move), reports.Count, podcast.Id, organisation.Id);
                return Failed(organisation, created, plan.AlreadyMoved, indexing: true);
            }

            // Episodes the Indexer or a curator changed while the reports were written are remapped before their
            // source rows go, so that edit is not lost.
            var current = await EpisodeNewsMoveChecks.ReadEpisodes(episodeRepository, podcast.Id,
                plan.ToMove.Select(episode => episode.Id).ToList(), cancellationToken);
            // An episode deleted (by a curator or the Indexer) between the plan and this read already has its news
            // report and search document, so it is reported as moved rather than dropped from every list.
            var currentIds = current.Select(episode => episode.Id).ToHashSet();
            var vanished = plan.ToMove.Select(episode => episode.Id).Where(id => !currentIds.Contains(id)).ToList();
            if (vanished.Count > 0)
            {
                logger.LogWarning(
                    "{method}: {count} episode row(s) of podcast '{podcastId}' were deleted during the move to news organisation '{organisationId}'; their news reports exist and they are reported as moved: {episodeIds}.",
                    nameof(Move), vanished.Count, podcast.Id, organisation.Id, string.Join(", ", vanished));
            }

            var changed = current
                .Where(episode => fingerprints[episode.Id] != Fingerprint(episode))
                .ToList();
            if (changed.Count > 0)
            {
                logger.LogInformation(
                    "{method}: {count} episode(s) of podcast '{podcastId}' changed during the move; remapping before delete.",
                    nameof(Move), changed.Count, podcast.Id);
                var remapped = MapReports(podcast, changed, organisation);
                foreach (var report in remapped)
                {
                    latestById[report.Id] = report;
                }

                await SaveReports(remapped);
                if (!await SwapSearch(organisation, remapped, cancellationToken))
                {
                    return Failed(organisation, created, plan.AlreadyMoved, indexing: true);
                }
            }

            // Last check before the only irreversible step: a concurrent delete of the organisation or of a report
            // would leave the episode with nowhere to live once its row is gone.
            if (await newsOrganisationRepository.GetNewsOrganisation(organisation.Id) is not { } currentOrganisation)
            {
                logger.LogError(
                    "{method}: News organisation '{organisationId}' is gone (changed concurrently). Episode rows kept; re-send to resume.",
                    nameof(Move), organisation.Id);
                return Failed(organisation, created, plan.AlreadyMoved, indexing: true);
            }

            var deletable = new List<Episode>();
            foreach (var episode in current)
            {
                if (await newsReportRepository.GetNewsReport(organisation.Id, episode.Id) is null)
                {
                    logger.LogError(
                        "{method}: News report '{episodeId}' is gone (changed concurrently). Episode row kept; re-send to resume.",
                        nameof(Move), episode.Id);
                    return Failed(organisation, created, plan.AlreadyMoved, indexing: true);
                }

                deletable.Add(episode);
            }

            foreach (var chunk in deletable.Chunk(LookupChunkSize))
            {
                await episodeRepository.DeleteMany(podcast.Id, chunk);
            }

            var moved = deletable.Select(episode => episode.Id).Concat(vanished).ToList();
            logger.LogInformation(
                "Moved {count} episode(s) from podcast '{podcastId}' to news organisation '{name}' ('{organisationId}', created {created}). The podcast is kept.",
                moved.Count, podcast.Id, currentOrganisation.Name, currentOrganisation.Id, created);
            await RaiseLatestReleased(currentOrganisation, moved.Select(id => latestById[id]));
            await DeleteShortLinks(podcast, deletable);
            return Accepted(currentOrganisation, created, moved, plan.AlreadyMoved);
        }
        catch (Exception ex)
        {
            logger.LogError(ex,
                "{method}: Failed moving {count} episode(s) of podcast '{podcastId}' to news. Episode rows kept; re-send to resume.",
                nameof(Move), episodeIds.Count, podcastId);
            return organisation is null || !organisationSaved
                ? new EpisodeNewsMoveResult(EpisodeNewsMoveStatus.Failed,
                    Error: "Unable to move to news. The source episodes were kept; re-send to resume")
                : Failed(organisation, created, plan?.AlreadyMoved ?? [], indexing: false);
        }
    }

    /// <summary>
    /// Reports keep Services only: missing <c>services.*.url</c> are filled from the episode's nested ids
    /// (deterministic, no platform calls, as the kind transfer does) before mapping. Flags are copied, except that
    /// <c>ignored</c> is cleared when it came only from the podcast's short-episode threshold
    /// (<see cref="CatalogueShortEpisodeIgnore.IsLengthDerivedIgnored"/>, shared with the kind transfer).
    /// </summary>
    private List<NewsReport> MapReports(
        Podcast podcast,
        IEnumerable<Episode> episodes,
        NewsOrganisation organisation) =>
        episodes
            .Select(episode =>
            {
                EpisodeServicePresence.EnsureServiceUrlsFromIds(episode, podcast.AppleId);
                var report = CatalogueParentKindMapper.ToNewsReport(episode, organisation);
                PlayableAuditCarry.Carry(episode, report);
                if (CatalogueShortEpisodeIgnore.IsLengthDerivedIgnored(podcast, episode, _postingMinimumDuration))
                {
                    report.Ignored = false;
                }

                return report;
            })
            .ToList();

    /// <summary>
    /// Raises <c>latestReleased</c> to the newest moved report, only when the stored value is still older (a
    /// conditional patch, no full-document save), as the TV move does. A created organisation has no YouTube channel,
    /// so no Indexer pass would raise it; later batches into an existing organisation need this. The move has already
    /// succeeded, so a failure is logged and does not fail the request.
    /// </summary>
    private async Task RaiseLatestReleased(NewsOrganisation organisation, IEnumerable<NewsReport> moved)
    {
        var released = moved.Select(report => report.ReleaseSort).DefaultIfEmpty().Max();
        if (released == default || (organisation.LatestReleased is { } latest && latest >= released))
        {
            return;
        }

        try
        {
            if (!await newsOrganisationRepository.RaiseLatestReleased(organisation.Id, released))
            {
                logger.LogWarning("{method}: News organisation '{organisationId}' was not found to patch latestReleased.",
                    nameof(RaiseLatestReleased), organisation.Id);
            }
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "{method}: latestReleased patch failed for news organisation '{organisationId}'.",
                nameof(RaiseLatestReleased), organisation.Id);
        }
    }

    /// <summary>
    /// The short-link key is the episode id (base 64), which the report keeps. As in the TV and film moves the record
    /// is deleted: with no record the Shortner looks the id up in search (now ContentKind NewsReport) and redirects in
    /// one hop, instead of via the kept podcast's page and the site's moved-kind redirect. Best effort.
    /// </summary>
    private async Task DeleteShortLinks(Podcast podcast, IReadOnlyList<Episode> episodes)
    {
        foreach (var chunk in episodes.Chunk(LookupChunkSize))
        {
            try
            {
                var result = await shortnerService.Delete(chunk.Select(episode => new PodcastEpisode(podcast, episode)));
                if (!result.Success)
                {
                    logger.LogWarning(
                        "{method}: Short-link records for {count} moved episode(s) of podcast '{podcastId}' were not deleted (absent, or the KV delete failed).",
                        nameof(DeleteShortLinks), chunk.Length, podcast.Id);
                }
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "{method}: Short-link delete failed for {count} moved episode(s) of podcast '{podcastId}'.",
                    nameof(DeleteShortLinks), chunk.Length, podcast.Id);
            }
        }
    }

    private async Task SaveReports(IReadOnlyList<NewsReport> reports) =>
        await Parallel.ForEachAsync(
            reports,
            new ParallelOptions { MaxDegreeOfParallelism = CatalogueBulkWrite.Parallelism },
            async (report, _) => await CatalogueBulkWrite.RetryThrottled(() => newsReportRepository.Save(report)));

    /// <summary>
    /// Same document shape as the news report edit and the news-report pull indexer, so the next pull run does not
    /// rewrite it. A removed report is dropped from the index instead of being rewritten as the new kind.
    /// </summary>
    private async Task<bool> SwapSearch(
        NewsOrganisation organisation,
        IReadOnlyList<NewsReport> reports,
        CancellationToken cancellationToken)
    {
        var excluded = reports
            .Where(report => CataloguePlayableSearchIndexEligibility.ShouldExcludeFromSearch(organisation, report))
            .Select(report => report.Id)
            .ToList();
        var documents = reports
            .Where(report => !excluded.Contains(report.Id))
            .Select(CataloguePlayableSearchDocument.For)
            .ToList();
        var uploaded = documents.Count == 0 || await searchSwap.UploadAsync(documents, cancellationToken);
        var deleted = excluded.Count == 0 || await searchSwap.DeleteAsync(excluded, cancellationToken);
        if (uploaded && deleted)
        {
            // D1 mirror (#1875), after Azure succeeded as in EpisodePodcastMoveService. The report has the episode's
            // id, so its upsert replaces the episode row; an excluded (removed) report is deleted.
            await CatalogueD1Mirror.UpsertAsync(d1SearchSync, logger, nameof(SwapSearch),
                reports.Where(report => !excluded.Contains(report.Id)).Select(D1SearchDocuments.For).ToList());
            await CatalogueD1Mirror.DeleteAsync(d1SearchSync, logger, nameof(SwapSearch), excluded);
        }

        return uploaded && deleted;
    }

    private static string Fingerprint(Episode episode) => JsonSerializer.Serialize(episode);

    /// <summary>
    /// Finds the target organisation, or builds (does not save) a new one. A name is matched among news organisations
    /// only, so a podcast with the same name is not a clash.
    /// </summary>
    private async Task<(NewsOrganisation? Organisation, bool Created, EpisodeNewsMoveResult? Stop)> ResolveOrganisation(
        EpisodeNewsMoveRequest request,
        CancellationToken cancellationToken)
    {
        var (match, stop) = await EpisodeNewsMoveChecks.MatchOrganisation(
            request, newsOrganisationRepository, nameRedirectGuard, logger, cancellationToken);
        if (stop is not null)
        {
            return (null, false, stop);
        }

        if (match is not null)
        {
            return (match, false, null);
        }

        var name = request.NewsOrganisationName!.Trim();
        var organisationId = Guid.NewGuid();
        var organisation = new NewsOrganisation(name)
        {
            Id = organisationId,
            FileKey = await fileKeyAllocator.Allocate(FileKeyKind.NewsOrganisation, name, organisationId),
            PublisherName = request.Publisher?.Trim() ?? string.Empty,
            // Same saved defaults as a kind-transferred or submit-created news organisation (bypass short, always
            // promote as hero), and no YouTube channel / playlist: the podcast keeps those.
            Indexing = CatalogueIndexingSource.ApplyNewsOrganisationCreationDefaults(null)
        };
        return (organisation, true, null);
    }

    private static EpisodeNewsMoveResult Accepted(
        NewsOrganisation organisation,
        bool created,
        IReadOnlyList<Guid> moved,
        IReadOnlyList<Guid> alreadyMoved) =>
        new(EpisodeNewsMoveStatus.Accepted, organisation.Id, organisation.Name.Trim(), created, moved, alreadyMoved,
            [], []);

    private static EpisodeNewsMoveResult Failed(
        NewsOrganisation organisation,
        bool created,
        IReadOnlyList<Guid> alreadyMoved,
        bool indexing) =>
        new(EpisodeNewsMoveStatus.Failed, organisation.Id, organisation.Name.Trim(), created, [], alreadyMoved, [], [],
            Error: "The move did not finish. The source episodes were kept; re-send to resume",
            FailureIndexing: indexing);

    private static EpisodeNewsMoveResult BadRequest(string error) =>
        new(EpisodeNewsMoveStatus.BadRequest, Error: error);
}
