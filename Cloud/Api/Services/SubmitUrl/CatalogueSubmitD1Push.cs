using Api.Services.Catalogue;
using Microsoft.Extensions.Logging;
using RedditPodcastPoster.EntitySearchIndexer.D1Search;
using RedditPodcastPoster.EntitySearchIndexer.Extensions;
using RedditPodcastPoster.Models.Catalogue;
using RedditPodcastPoster.Models.Films;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using RedditPodcastPoster.UrlSubmission.Models;

namespace Api.Services.SubmitUrl;

/// <summary>
/// The D1 half of <see cref="CatalogueSubmitSearchIndexing"/> (#2132). A submit only holds a podcast-shaped copy of a
/// news report or TV episode, and a D1 upsert replaces the whole row, so the document is built from the stored item.
/// Never throws: the item is already saved and the hourly drip also sends it.
/// </summary>
public interface ICatalogueSubmitD1Push
{
    Task PlayableAsync(CatalogueSearchSource source);

    Task FilmAsync(Film film);
}

public class CatalogueSubmitD1Push(
    ID1SearchSyncClient d1SearchSync,
    INewsReportRepository newsReportRepository,
    ITvShowEpisodeRepository tvShowEpisodeRepository,
    ILogger<CatalogueSubmitD1Push> logger) : ICatalogueSubmitD1Push
{
    public async Task PlayableAsync(CatalogueSearchSource source)
    {
        try
        {
            var id = source.Episode.Id;
            D1SearchDocument? document = null;
            if (source.Kind is CatalogueParentKind.NewsOrganisation or CatalogueParentKind.NewsShow)
            {
                var report = await newsReportRepository.GetBy(x => x.Id == id);
                if (report is not null && !CataloguePlayableSearchDocument.ShouldExcludeFromSearch(report))
                {
                    document = D1SearchDocuments.For(report);
                }
            }
            else
            {
                var episode = await tvShowEpisodeRepository.GetTvShowEpisode(source.Parent.Id, id);
                if (episode is not null && !CataloguePlayableSearchDocument.ShouldExcludeFromSearch(episode))
                {
                    document = D1SearchDocuments.For(episode);
                }
            }

            if (document is not null)
            {
                await CatalogueD1Mirror.UpsertAsync(d1SearchSync, logger, nameof(PlayableAsync), [document]);
            }
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "D1 search sync failed reading submitted item '{PlayableId}'; the submit is unaffected.",
                source.Episode.Id);
        }
    }

    public async Task FilmAsync(Film film)
    {
        if (!CataloguePlayableSearchDocument.ShouldExcludeFromSearch(film))
        {
            await CatalogueD1Mirror.UpsertAsync(d1SearchSync, logger, nameof(FilmAsync), [D1SearchDocuments.For(film)]);
        }
    }
}
