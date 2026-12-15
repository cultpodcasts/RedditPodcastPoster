using Microsoft.Extensions.Logging;
using RedditPodcastPoster.Models.TvShows;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using RedditPodcastPoster.TheTvdb.Clients;

namespace RedditPodcastPoster.Catalogue.TvShows;

/// <summary>Reads only: TheTVDB's episode list and the show's stored episodes. Writes nothing.</summary>
public sealed class TvShowEpisodeListDiff(
    ITheTvdbClient tvdbClient,
    ITvShowEpisodeRepository episodeRepository,
    TimeProvider timeProvider,
    ILogger<TvShowEpisodeListDiff> logger) : ITvShowEpisodeListDiff
{
    public async Task<TvShowEpisodeListDiffReport> DiffAsync(
        TvShow tvShow,
        TvShowEpisodeListDiffOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        options ??= new TvShowEpisodeListDiffOptions();
        if (tvShow.Removed == true)
        {
            return TvShowEpisodeListDiffReport.Skipped(
                tvShow, TvShowEpisodeListDiffStatus.SkippedShowRemoved, "The show is removed.");
        }

        if (tvShow.TvdbId is not { } seriesId)
        {
            return TvShowEpisodeListDiffReport.Skipped(
                tvShow, TvShowEpisodeListDiffStatus.SkippedNoTvdbId, "The show has no TheTVDB series id.");
        }

        try
        {
            var upstream = await tvdbClient.GetEpisodesAsync(seriesId, cancellationToken).ConfigureAwait(false);
            var stored = new List<StoredTvEpisode>();
            await foreach (var episode in episodeRepository.GetByTvShowId(tvShow.Id)
                               .WithCancellation(cancellationToken).ConfigureAwait(false))
            {
                stored.Add(StoredTvEpisode.From(episode));
            }

            var today = DateOnly.FromDateTime(timeProvider.GetUtcNow().UtcDateTime);
            return TvShowEpisodeListDiffer.Diff(tvShow, upstream, stored, options, today);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "Episode-list diff for TV show {TvShowId} failed reading TheTVDB series {SeriesId}.",
                tvShow.Id, seriesId);
            return new TvShowEpisodeListDiffReport(
                tvShow.Id, tvShow.Name, seriesId, TvShowEpisodeListDiffStatus.UpstreamFailed,
                ex.Message, 0, 0, [], [], 0, 0, 0, 0);
        }
    }
}
