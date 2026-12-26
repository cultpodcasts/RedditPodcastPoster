using Microsoft.Extensions.Logging;
using RedditPodcastPoster.EntitySearchIndexer.Services;
using RedditPodcastPoster.Models.Films;
using RedditPodcastPoster.Search.Models;
using RedditPodcastPoster.UrlSubmission.Models;
using RedditPodcastPoster.UrlSubmission.Staging;

namespace Api.Services.SubmitUrl;

/// <summary>
/// The host's search upload for a committed staged item (#1684 step 4). Delegates to the same helpers a direct submit
/// uses: a podcast episode by id (<see cref="IEpisodeSearchIndexerService"/>, as <c>SubmitUrlService</c> does), a TV
/// episode or news report from its parent (<see cref="CatalogueSubmitSearchIndexing"/>) and a film
/// (<see cref="CatalogueSubmitSearchIndexing.IndexFilmAsync"/>). A failure is logged and reported as false, never thrown.
/// </summary>
public sealed class StagedSubmissionSearchUploader(
    IPlayableSearchDocumentSwap playableSearch,
    ICatalogueSubmitD1Push d1Push,
    IEpisodeSearchIndexerService episodeSearchIndexer,
    ILogger<StagedSubmissionSearchUploader> logger) : IStagedSubmissionSearchUploader
{
    public async Task<bool> UploadPodcastEpisodeAsync(Guid episodeId, CancellationToken cancellationToken = default)
    {
        try
        {
            var response = await episodeSearchIndexer.IndexEpisode(episodeId, cancellationToken);
            if (response.IndexerState == IndexerState.Executed)
            {
                return true;
            }

            logger.LogError(
                "Failed to index episode '{EpisodeId}' after staged commit. Indexer state: {IndexerState}, request state: {EpisodeIndexRequestState}.",
                episodeId,
                response.IndexerState,
                response.EpisodeIndexRequestState);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "Failed to index episode '{EpisodeId}' after staged commit.", episodeId);
        }

        return false;
    }

    public async Task<bool> UploadEpisodeAsync(CatalogueSearchSource source, CancellationToken cancellationToken = default)
    {
        var uploaded = await CatalogueSubmitSearchIndexing.IndexAsync(playableSearch, source, logger, cancellationToken);
        await d1Push.PlayableAsync(source);
        return uploaded;
    }

    public async Task<bool> UploadFilmAsync(Film film, CancellationToken cancellationToken = default)
    {
        var uploaded = await CatalogueSubmitSearchIndexing.IndexFilmAsync(playableSearch, film, logger, cancellationToken);
        await d1Push.FilmAsync(film);
        return uploaded;
    }
}
