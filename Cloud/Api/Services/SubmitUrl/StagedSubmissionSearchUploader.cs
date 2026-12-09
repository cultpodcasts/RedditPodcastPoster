using Microsoft.Extensions.Logging;
using RedditPodcastPoster.EntitySearchIndexer.Services;
using RedditPodcastPoster.Models.Films;
using RedditPodcastPoster.Search.Models;
using RedditPodcastPoster.UrlSubmission.Models;
using RedditPodcastPoster.UrlSubmission.Staging;

namespace Api.Services.SubmitUrl;

/// <summary>
/// The host's search upload for a committed staged item (#1684 step 4). Delegates to the same helpers a direct submit
/// uses (<see cref="CatalogueSubmitSearchIndexing"/>), so the document is the one a direct submit writes.
/// </summary>
public sealed class StagedSubmissionSearchUploader(
    IPlayableSearchDocumentSwap playableSearch,
    ILogger<StagedSubmissionSearchUploader> logger) : IStagedSubmissionSearchUploader
{
    public Task<bool> UploadEpisodeAsync(CatalogueSearchSource source, CancellationToken cancellationToken = default) =>
        CatalogueSubmitSearchIndexing.IndexAsync(playableSearch, source, logger, cancellationToken);

    public Task<bool> UploadFilmAsync(Film film, CancellationToken cancellationToken = default) =>
        CatalogueSubmitSearchIndexing.IndexFilmAsync(playableSearch, film, logger, cancellationToken);
}
