using RedditPodcastPoster.EntitySearchIndexer.D1Search;
using Api.Services.Episodes;
using Microsoft.Extensions.Logging;
using RedditPodcastPoster.EntitySearchIndexer;
using RedditPodcastPoster.EntitySearchIndexer.Extensions;
using RedditPodcastPoster.EntitySearchIndexer.Models;
using RedditPodcastPoster.EntitySearchIndexer.Services;
using RedditPodcastPoster.Models.Catalogue;
using RedditPodcastPoster.Models.Episodes;
using RedditPodcastPoster.Models.Films;
using RedditPodcastPoster.Models.News;
using RedditPodcastPoster.Models.TvShows;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using RedditPodcastPoster.Search.Models;
using RedditPodcastPoster.UrlShortening.Services;

namespace Api.Services.Catalogue;

/// <summary>
/// The search and short-link step of a news report, TV episode or film edit, after the save. It brings these edits to
/// parity with the podcast episode edit (<see cref="EpisodeUpdateService"/>):
/// <list type="bullet">
/// <item><c>removed=true</c> deletes the search document and the short-link record (every time, so a retry finishes
/// the job). A migrated item keeps the short-link record it was given as a podcast episode, under the same id.</item>
/// <item>Otherwise the search document is pushed straight away (merge-or-upload under the item id), or deleted when the
/// parent is removed, the same filter as the sibling pull indexer — and, like
/// <see cref="EpisodeSearchIndexEligibility"/>, the live parent's <c>Removed</c> is consulted as well as the child's
/// denormalised <c>ParentRemoved</c> (see <see cref="CataloguePlayableSearchIndexEligibility"/>). That indexer still
/// re-reads the item by <c>_ts</c>, so this only makes the change visible sooner.</item>
/// </list>
/// The Cosmos save has already succeeded, so a search or short-link failure is logged and does not fail the edit.
/// </summary>
public class CataloguePlayableSearchSync(
    IPlayableSearchDocumentSwap searchUpload,
    ID1SearchSyncClient d1SearchSync,
    EpisodeSearchIndexCleanup searchIndexCleanup,
    IShortnerService shortnerService,
    ITvShowRepository tvShowRepository,
    INewsOrganisationRepository newsOrganisationRepository,
    INewsShowRepository newsShowRepository,
    ILogger<CataloguePlayableSearchSync> logger)
{
    public async Task<EntitySearchIndexerResponse?> AfterSave(
        NewsReport report,
        PodcastEpisode shortLinkTarget,
        bool removedByChange,
        CancellationToken cancellationToken,
        bool youTubeAlternatesCleared = false)
    {
        var organisation = await newsOrganisationRepository.GetNewsOrganisation(report.NewsOrganisationId);
        if (organisation is null)
        {
            // Fail-open to denorm so orphans still push when ParentRemoved says eligible; warn so a
            // ParentChangeCascade-lag Cosmos miss is visible (stable App Insights prefix).
            logger.LogWarning(
                "CataloguePlayableSearchSyncParentMiss: GetNewsOrganisation returned null for {OrganisationId} on report {ReportId}; falling back to denormalised ParentRemoved eligibility.",
                report.NewsOrganisationId, report.Id);
        }

        NewsShow? show = null;
        if (report.NewsShowId is { } showId)
        {
            show = await newsShowRepository.GetNewsShow(showId);
            if (show is null)
            {
                logger.LogWarning(
                    "CataloguePlayableSearchSyncParentMiss: GetNewsShow returned null for {NewsShowId} on report {ReportId}; falling back to organisation and denormalised ParentRemoved eligibility.",
                    showId, report.Id);
            }
        }

        var excluded = CataloguePlayableSearchIndexEligibility.ShouldExcludeFromSearch(organisation, show, report);

        return await AfterSave(
            report.Id,
            report.NewsOrganisationName ?? string.Empty,
            removedByChange,
            excluded,
            () =>
            {
                var document = CataloguePlayableSearchDocument.For(report);
                if (youTubeAlternatesCleared && document.YouTubeAlternates is null)
                {
                    document.YouTubeAlternates = [];
                }

                return document;
            },
            () => D1SearchDocuments.For(report),
            shortLinkTarget,
            cancellationToken);
    }

    public async Task<EntitySearchIndexerResponse?> AfterSave(
        TvShowEpisode episode,
        PodcastEpisode shortLinkTarget,
        bool removedByChange,
        CancellationToken cancellationToken,
        bool youTubeAlternatesCleared = false)
    {
        var show = await tvShowRepository.GetTvShow(episode.TvShowId);
        bool excluded;
        if (show is null)
        {
            logger.LogWarning(
                "CataloguePlayableSearchSyncParentMiss: GetTvShow returned null for {TvShowId} on episode {EpisodeId}; falling back to denormalised ParentRemoved eligibility.",
                episode.TvShowId, episode.Id);
            excluded = CataloguePlayableSearchIndexEligibility.ShouldExcludeFromSearch(episode);
        }
        else
        {
            excluded = CataloguePlayableSearchIndexEligibility.ShouldExcludeFromSearch(show, episode);
        }

        return await AfterSave(
            episode.Id,
            episode.TvShowName ?? string.Empty,
            removedByChange,
            excluded,
            () =>
            {
                var document = CataloguePlayableSearchDocument.For(episode);
                if (youTubeAlternatesCleared && document.YouTubeAlternates is null)
                {
                    document.YouTubeAlternates = [];
                }

                return document;
            },
            () => D1SearchDocuments.For(episode),
            shortLinkTarget,
            cancellationToken);
    }

    /// <param name="trailersCleared">
    /// True when the edit removed the film's last trailer. A film with no trailers omits <c>trailers</c> (so films
    /// keep pushing before the index has the field), and merge-or-upload ignores an omitted field, so this sends
    /// <c>[]</c> to clear the stale list.
    /// </param>
    /// <param name="youTubeAlternatesCleared">
    /// True when the edit removed the film's last additional YouTube upload. Same merge-or-upload rule as
    /// <paramref name="trailersCleared"/>: send <c>[]</c> so the stale list is cleared (RPP #1411).
    /// </param>
    public Task<EntitySearchIndexerResponse?> AfterSave(
        Film film,
        PodcastEpisode shortLinkTarget,
        bool removedByChange,
        CancellationToken cancellationToken,
        bool trailersCleared = false,
        bool youTubeAlternatesCleared = false) =>
        AfterSave(
            film.Id,
            film.Name,
            removedByChange,
            CataloguePlayableSearchIndexEligibility.ShouldExcludeFromSearch(film),
            () =>
            {
                var document = CataloguePlayableSearchDocument.For(film);
                if (trailersCleared && document.Trailers is null)
                {
                    document.Trailers = [];
                }

                if (youTubeAlternatesCleared && document.YouTubeAlternates is null)
                {
                    document.YouTubeAlternates = [];
                }

                return document;
            },
            () => D1SearchDocuments.For(film),
            shortLinkTarget,
            cancellationToken);

    /// <summary>
    /// The search step after a curator's on-demand index of a TV show or news organisation. The saved items are pushed
    /// in one batch (merge-or-upload under each id); an item removed by elimination terms, or under a removed parent,
    /// is deleted from search instead, the same filter as the pull indexer. Short links are not touched, as the hourly
    /// indexer does not touch them. Items are already saved, so a search failure is logged and reported, not thrown.
    /// </summary>
    /// <returns><c>NoDocuments</c> when nothing changed; otherwise Executed, or Failure when any push or delete failed.</returns>
    public async Task<EntitySearchIndexerResponse> AfterIndex(
        Publisher parent,
        IReadOnlyList<Playable> changed,
        CancellationToken cancellationToken)
    {
        if (changed.Count == 0)
        {
            return new EntitySearchIndexerResponse { EpisodeIndexRequestState = EpisodeIndexRequestState.NoDocuments };
        }

        try
        {
            NewsOrganisation? newsShowOrganisation = null;
            if (parent is NewsShow newsShow)
            {
                newsShowOrganisation = await newsOrganisationRepository.GetNewsOrganisation(newsShow.NewsOrganisationId);
                if (newsShowOrganisation is null)
                {
                    logger.LogWarning(
                        "CataloguePlayableSearchSyncParentMiss: GetNewsOrganisation returned null for {OrganisationId} on news show {NewsShowId} after index.",
                        newsShow.NewsOrganisationId, newsShow.Id);
                }
            }

            var excluded = changed.Where(x => ShouldExcludeAfterIndex(parent, x, newsShowOrganisation))
                .Select(x => x.Id)
                .ToList();
            var documents = changed.Where(x => !ShouldExcludeAfterIndex(parent, x, newsShowOrganisation))
                .Select(ToSearchDocument)
                .ToList();
            var succeeded = true;
            if (excluded.Count > 0)
            {
                succeeded &= await searchIndexCleanup.DeleteSearchEntries(parent.Name, excluded, cancellationToken);
            }

            if (documents.Count > 0)
            {
                var pushed = await searchUpload.UploadAsync(documents, cancellationToken);
                if (!pushed)
                {
                    logger.LogError("Failed to push {count} search documents of '{parentName}' after an on-demand index.",
                        documents.Count, parent.Name);
                }

                succeeded &= pushed;
                await CatalogueD1Mirror.UpsertAsync(d1SearchSync, logger, nameof(AfterIndex),
                    changed.Where(x => !excluded.Contains(x.Id)).Select(ToD1Document).ToList());
            }

            return new EntitySearchIndexerResponse
                { IndexerState = succeeded ? IndexerState.Executed : IndexerState.Failure };
        }
        catch (Exception ex)
        {
            logger.LogError(ex,
                "On-demand index of '{parentName}' saved {count} items but the search step failed. The pull indexer will pick them up.",
                parent.Name, changed.Count);
            return new EntitySearchIndexerResponse { IndexerState = IndexerState.Failure };
        }
    }

    private static bool ShouldExcludeAfterIndex(
        Publisher parent,
        Playable playable,
        NewsOrganisation? newsShowOrganisation) =>
        (parent, playable) switch
        {
            (TvShow show, TvShowEpisode episode) =>
                CataloguePlayableSearchIndexEligibility.ShouldExcludeFromSearch(show, episode),
            (NewsOrganisation organisation, NewsReport report) =>
                CataloguePlayableSearchIndexEligibility.ShouldExcludeFromSearch(organisation, report),
            (NewsShow show, NewsReport report) =>
                CataloguePlayableSearchIndexEligibility.ShouldExcludeFromSearch(newsShowOrganisation, show, report),
            _ => CataloguePlayableSearchIndexEligibility.ShouldExcludeFromSearch(playable)
        };

    private static D1SearchDocument ToD1Document(Playable playable) => playable switch
    {
        TvShowEpisode episode => D1SearchDocuments.For(episode),
        NewsReport report => D1SearchDocuments.For(report),
        _ => throw new ArgumentOutOfRangeException(nameof(playable), playable.GetType().Name,
            "Only TV episodes and news reports are indexed on demand.")
    };

    private static EpisodeSearchRecord ToSearchDocument(Playable playable) => playable switch
    {
        TvShowEpisode episode => CataloguePlayableSearchDocument.For(episode),
        NewsReport report => CataloguePlayableSearchDocument.For(report),
        _ => throw new ArgumentOutOfRangeException(nameof(playable), playable.GetType().Name,
            "Only TV episodes and news reports are indexed on demand.")
    };

    /// <summary>
    /// After a hard delete from Cosmos: remove the search document and short-link record (same cleanup as
    /// <c>removed=true</c> on edit). Failures are logged and swallowed so the Cosmos delete is not rolled back.
    /// </summary>
    public async Task AfterHardDelete(
        Guid id,
        string parentName,
        PodcastEpisode shortLinkTarget,
        CancellationToken cancellationToken)
    {
        try
        {
            await searchIndexCleanup.DeleteSearchEntry(parentName, id, cancellationToken);
            await DeleteShortLink(id, shortLinkTarget);
        }
        catch (Exception ex)
        {
            logger.LogError(ex,
                "Cosmos delete succeeded for '{id}' of '{parentName}' but the search or short-link cleanup failed.",
                id, parentName);
        }
    }

    /// <returns>The indexer state when a document was pushed; null when the step deleted (or failed before pushing).</returns>
    private async Task<EntitySearchIndexerResponse?> AfterSave(
        Guid id,
        string parentName,
        bool removedByChange,
        bool excluded,
        Func<EpisodeSearchRecord> document,
        Func<D1SearchDocument> d1Document,
        PodcastEpisode shortLinkTarget,
        CancellationToken cancellationToken)
    {
        try
        {
            if (removedByChange)
            {
                // EpisodeSearchIndexCleanup logs and swallows its own failures.
                await searchIndexCleanup.DeleteSearchEntry(parentName, id, cancellationToken);
                await DeleteShortLink(id, shortLinkTarget);
                return null;
            }

            if (excluded)
            {
                await searchIndexCleanup.DeleteSearchEntry(parentName, id, cancellationToken);
                return null;
            }

            var pushed = await searchUpload.UploadAsync([document()], cancellationToken);
            // D1 is pushed whatever Azure answered: Cosmos is the source of truth (#2132).
            await CatalogueD1Mirror.UpsertAsync(d1SearchSync, logger, nameof(AfterSave), [d1Document()]);
            if (!pushed)
            {
                logger.LogError("Failed to push search document '{id}' of '{parentName}' after a catalogue edit.", id,
                    parentName);
            }

            return new EntitySearchIndexerResponse
                { IndexerState = pushed ? IndexerState.Executed : IndexerState.Failure };
        }
        catch (Exception ex)
        {
            logger.LogError(ex,
                "Cosmos save succeeded for '{id}' of '{parentName}' but the search or short-link step failed. Returning Accepted so a curator retry is not required.",
                id, parentName);
            return null;
        }
    }

    private async Task DeleteShortLink(Guid id, PodcastEpisode shortLinkTarget)
    {
        // The short-link key is the item id (base 64), the same for the pre-PATCH projection and the saved item.
        var result = await shortnerService.Delete(shortLinkTarget);
        if (!result.Success)
        {
            logger.LogWarning("Short-link record for '{id}' was not deleted (absent, or the KV delete failed).", id);
        }
    }
}
