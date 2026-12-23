using Api.Models;
using Api.Services.Episodes;
using Microsoft.Extensions.Logging;
using RedditPodcastPoster.CloudflareRedirect.Models;
using RedditPodcastPoster.CloudflareRedirect.Services;
using RedditPodcastPoster.Models.Catalogue;
using RedditPodcastPoster.ContentPublisher.Publishers;
using RedditPodcastPoster.Models.Cosmos;
using RedditPodcastPoster.Models.Films;
using RedditPodcastPoster.Models.News;
using RedditPodcastPoster.Models.TvShows;
using RedditPodcastPoster.Persistence.Abstractions.FileKeys;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using RedditPodcastPoster.UrlSubmission.Services;

namespace Api.Services.Catalogue;

/// <summary>
/// Renames a news organisation, TV show, film or news show the way <c>PodcastRenameService</c> renames a podcast:
/// <list type="number">
/// <item>Reject a new name containing <c>/</c> (InvalidName) and a clash with another entity of the same kind,
/// compared case-insensitively (Conflict).</item>
/// <item>Record the redirect in the Cloudflare KV redirect namespace (<see cref="IRedirectService"/>), with the same
/// loop guard. If the guard refuses, the result is BadRequest and nothing is changed.</item>
/// <item>Copy the new name onto the denormalised children (<c>newsOrganisationName</c> / <c>tvShowName</c>), as
/// <c>HydrateDetachedEpisodePodcastProjection</c> copies <c>podcastName</c>. A news organisation's news shows also
/// carry <c>newsOrganisationName</c> (#1650); it is patched on its own so the indexer's fields are not overwritten.</item>
/// <item>Update search straight away (<see cref="PlayableSearchRename"/>), as the podcast rename runs
/// <c>IndexEpisodes</c>.</item>
/// <item>Leave the stored <c>fileKey</c> unchanged, as a podcast rename does, unless it is empty or a placeholder
/// (<see cref="IFileKeyAllocator.RepairIfUnusable"/>): then it gets a usable, unique key from the new name.</item>
/// </list>
/// The differences are for safety. The entity is addressed by guid or by a unique name (one entity, so there is no
/// TooMany). Children are saved before the parent, and only the ones that changed, so a failed run can be retried with
/// the same request. A retry after the parent was saved finds the new name already in place: it skips the redirect,
/// repairs any stale children and re-runs the search update. The redirect is not written while another entity of the
/// same kind still has the old name, because the old URL still belongs to that entity.
/// </summary>
public class CatalogueRenameService(
    INewsOrganisationRepository newsOrganisationRepository,
    INewsReportRepository newsReportRepository,
    INewsShowRepository newsShowRepository,
    ITvShowRepository tvShowRepository,
    ITvShowEpisodeRepository tvShowEpisodeRepository,
    IFilmRepository filmRepository,
    IRedirectService redirectService,
    PlayableSearchRename searchRename,
    EpisodeSearchIndexCleanup searchIndexCleanup,
    IFileKeyAllocator fileKeyAllocator,
    ITvShowLinksPublisher tvShowLinksPublisher,
    ILogger<CatalogueRenameService> logger) : ICatalogueRenameService
{
    public Task<CatalogueRenameResult> RenameNewsOrganisation(CatalogueRenameCommand command, CancellationToken c) =>
        Rename(
            CatalogueRedirectKind.NewsOrganisation,
            FileKeyKind.NewsOrganisation,
            newsOrganisationRepository,
            newsOrganisationRepository.GetNewsOrganisation,
            command,
            async (organisation, ct) =>
            {
                // A show report keeps the show's search terms, language and removed flag (#1644); only the
                // organisation name/id are refreshed. Re-projecting it with the desk-report rule would overwrite them.
                var showsById = new Dictionary<Guid, NewsShow>();
                var showsStream = newsShowRepository.GetByNewsOrganisationId(organisation.Id);
                if (showsStream is not null)
                {
                    await foreach (var show in showsStream.WithCancellation(ct))
                    {
                        showsById[show.Id] = show;
                    }
                }

                await SyncNewsShowOrganisationNames(organisation, showsById.Values, ct);

                return (await ParentChangeCascade.Run(
                    newsReportRepository.GetByNewsOrganisationId(organisation.Id),
                    report => report.SyncOrganisationCascade(
                        organisation,
                        report.NewsShowId is { } showId ? showsById.GetValueOrDefault(showId) : null).Updated,
                    newsReportRepository.Save,
                    parentRemovedRequested: false,
                    organisation.Name,
                    searchIndexCleanup,
                    logger,
                    ct)).ChildIds;
            },
            newsOrganisationRepository.Save,
            PlayableSearchRename.SeriesNameField,
            c);

    /// <summary>
    /// Copies the organisation's name onto each of its news shows' denormalised <c>newsOrganisationName</c> (#1650),
    /// as the reports get it. Only a show whose name differs is written, so a retry after a partial run (or a show
    /// already in sync) is a no-op. The write is a single-field patch (<see cref="INewsShowRepository.PatchNewsOrganisationName"/>),
    /// not a <c>Save</c> of the document read here, so the indexer's <c>lastIndexed</c> / <c>latestReleased</c> written
    /// since that read are never overwritten. The in-memory show is updated too, so the report cascade sees the new name.
    /// A show deleted mid-rename needs no sync and is skipped.
    /// </summary>
    private async Task SyncNewsShowOrganisationNames(
        NewsOrganisation organisation,
        IEnumerable<NewsShow> shows,
        CancellationToken ct)
    {
        var name = organisation.Name.Trim();
        foreach (var show in shows.Where(s => s.NewsOrganisationName != name).ToList())
        {
            ct.ThrowIfCancellationRequested();
            if (!await newsShowRepository.PatchNewsOrganisationName(show.Id, name))
            {
                logger.LogWarning(
                    "News show '{ShowId}' was deleted during the rename of news organisation '{OrganisationId}'; not synced.",
                    show.Id, organisation.Id);
                continue;
            }

            show.NewsOrganisationName = name;
        }
    }

    public Task<CatalogueRenameResult> RenameTvShow(CatalogueRenameCommand command, CancellationToken c) =>
        Rename(
            CatalogueRedirectKind.TvShow,
            FileKeyKind.TvShow,
            tvShowRepository,
            tvShowRepository.GetTvShow,
            command,
            async (show, ct) => (await ParentChangeCascade.Run(
                tvShowEpisodeRepository.GetByTvShowId(show.Id),
                episode => episode.SetTvShowProperties(show).Updated,
                tvShowEpisodeRepository.Save,
                parentRemovedRequested: false,
                show.Name,
                searchIndexCleanup,
                logger,
                ct)).ChildIds,
            SaveRenamedTvShow,
            PlayableSearchRename.SeriesNameField,
            c);

    /// <summary>
    /// The name (and a repaired file key) is copied onto a freshly read TV show. A trailer attached after the rename loaded the
    /// show stays, because the replace is ETag-guarded and retried on 412 (RPP #1412).
    /// </summary>
    private async Task SaveRenamedTvShow(TvShow show)
    {
        var name = show.Name;
        var fileKey = show.FileKey;
        if (await tvShowRepository.Update(show.Id, latest =>
            {
                latest.Name = name;
                latest.FileKey = fileKey;
                return true;
            }) is null)
        {
            throw new InvalidOperationException($"TV show '{show.Id}' was deleted during the rename.");
        }

        // The published watch links are keyed by show name (RPP #1895).
        if (show.Services is not null)
        {
            await tvShowLinksPublisher.PublishTvShowLinks();
        }
    }

    public Task<CatalogueRenameResult> RenameFilm(CatalogueRenameCommand command, CancellationToken c) =>
        Rename(
            CatalogueRedirectKind.Film,
            FileKeyKind.Film,
            filmRepository,
            filmRepository.GetFilm,
            command,
            (film, _) => Task.FromResult<IReadOnlyList<Guid>>([film.Id]),
            SaveRenamedFilm,
            PlayableSearchRename.TitleField,
            c);

    /// <summary>
    /// The name (and a repaired file key) is copied onto a freshly read film. A trailer attached after the rename loaded the film stays,
    /// because the replace is ETag-guarded and retried on 412.
    /// </summary>
    private async Task SaveRenamedFilm(Film film)
    {
        var name = film.Name;
        var fileKey = film.FileKey;
        if (await filmRepository.Update(film.Id, latest =>
            {
                latest.Name = name;
                latest.FileKey = fileKey;
                return true;
            }) is null)
        {
            throw new InvalidOperationException($"Film '{film.Id}' was deleted during the rename.");
        }
    }

    /// <summary>
    /// A news show is renamed like a TV show: the name is unique across all news shows (the website addresses it by
    /// display name), the redirect is <c>newsshow/{old}</c> -> <c>{new}</c> (independent of the owning organisation),
    /// and the show's reports keep their <c>newsShowName</c> in step. The stored <c>fileKey</c> is left alone unless it
    /// is unusable, as for the other kinds. Only the name and file key are written to the show, as a patch.
    /// </summary>
    public Task<CatalogueRenameResult> RenameNewsShow(CatalogueRenameCommand command, CancellationToken c) =>
        Rename(
            CatalogueRedirectKind.NewsShow,
            FileKeyKind.NewsShow,
            newsShowRepository,
            newsShowRepository.GetNewsShow,
            command,
            async (show, ct) =>
            {
                var organisation = await newsOrganisationRepository.GetNewsOrganisation(show.NewsOrganisationId);
                return (await ParentChangeCascade.Run(
                    newsReportRepository.GetByNewsOrganisationId(
                        show.NewsOrganisationId, report => report.NewsShowId == show.Id),
                    report => report.SetNewsShowProperties(show, organisation?.Removed).Updated,
                    newsReportRepository.Save,
                    parentRemovedRequested: false,
                    show.Name,
                    searchIndexCleanup,
                    logger,
                    ct)).ChildIds;
            },
            SaveRenamedNewsShow,
            PlayableSearchRename.NewsShowNameField,
            c);

    private async Task SaveRenamedNewsShow(NewsShow show)
    {
        if (!await newsShowRepository.PatchRename(show.Id, show.Name, show.FileKey))
        {
            throw new InvalidOperationException($"News show '{show.Id}' was deleted during the rename.");
        }
    }

    private async Task<CatalogueRenameResult> Rename<TEntity>(
        CatalogueRedirectKind kind,
        FileKeyKind fileKeyKind,
        IFilterableRepository<TEntity> repository,
        Func<Guid, Task<TEntity?>> getById,
        CatalogueRenameCommand command,
        Func<TEntity, CancellationToken, Task<IReadOnlyList<Guid>>> propagate,
        Func<TEntity, Task> save,
        string searchField,
        CancellationToken c) where TEntity : Publisher
    {
        try
        {
            var newName = command.NewName?.Trim() ?? "";
            if (newName.Length == 0)
            {
                return new CatalogueRenameResult(CatalogueRenameStatus.BadRequest);
            }

            if (newName.Contains('/'))
            {
                logger.LogError("New {kind} name contains invalid-character: '{NewName}'.", kind, newName);
                return new CatalogueRenameResult(CatalogueRenameStatus.InvalidName);
            }

            TEntity? entity;
            if (Guid.TryParse(command.Identifier, out var id))
            {
                entity = await getById(id);
            }
            else
            {
                var matches = await PublisherNameAttachLookup.FindByName(
                    repository, PodcastRouteNameNormalizer.Normalize(command.Identifier), c);
                if (matches.Count > 1)
                {
                    return new CatalogueRenameResult(CatalogueRenameStatus.Conflict,
                        AmbiguousIds: matches.Select(x => x.Id).ToArray());
                }

                entity = matches.SingleOrDefault();
            }

            if (entity is null)
            {
                logger.LogError("{kind} not found with identifier '{identifier}'.", kind, command.Identifier);
                return new CatalogueRenameResult(CatalogueRenameStatus.NotFound);
            }

            var oldName = entity.Name;
            CatalogueRedirect? redirect = null;
            var alreadyRenamed = oldName == newName;
            if (!alreadyRenamed)
            {
                var clashes = await PublisherNameAttachLookup.FindByName(repository, newName, c);
                if (clashes.Any(x => x.Id != entity.Id))
                {
                    logger.LogError("{kind} found with new-name '{newName}'.", kind, newName);
                    return new CatalogueRenameResult(CatalogueRenameStatus.Conflict);
                }

                var homonyms = await PublisherNameAttachLookup.FindByName(repository, oldName, c);
                if (homonyms.Any(x => x.Id != entity.Id))
                {
                    logger.LogWarning(
                        "Not redirecting {kind} '{oldName}' -> '{newName}': another {kind} still has the old name.",
                        kind, oldName, newName, kind);
                }
                else
                {
                    redirect = new CatalogueRedirect(kind, oldName, newName);
                    if (!await redirectService.IsCatalogueRedirectSafe(redirect))
                    {
                        return new CatalogueRenameResult(CatalogueRenameStatus.BadRequest);
                    }
                }

                entity.Name = newName;
                entity.FileKey = await fileKeyAllocator.RepairIfUnusable(
                    fileKeyKind, newName, entity.Id, entity.FileKey);
            }

            // Children, then the redirect, then the parent. If the children fail, no redirect is live and the old URL
            // still works; if the redirect fails, the parent is unsaved. Either way a retry of the same request
            // finishes the rename.
            var playableIds = await propagate(entity, c);
            if (!alreadyRenamed)
            {
                if (redirect != null && !await redirectService.CreateCatalogueRedirect(redirect))
                {
                    return new CatalogueRenameResult(CatalogueRenameStatus.BadRequest);
                }

                await save(entity);
                logger.LogInformation("Renamed {kind} '{oldName}' to '{newName}'.", kind, oldName, newName);
            }

            var indexed = await searchRename.SetField(searchField, newName, playableIds, c);
            logger.LogInformation("Search-index run-state: {indexState}.", indexed);
            return new CatalogueRenameResult(CatalogueRenameStatus.Ok, indexed);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "{method}: Failed to rename {kind} '{identifier}'.", nameof(Rename), kind,
                command.Identifier);
            return new CatalogueRenameResult(CatalogueRenameStatus.Failed);
        }
    }
}
