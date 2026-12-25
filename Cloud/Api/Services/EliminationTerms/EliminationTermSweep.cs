using System.Linq.Expressions;
using Api.Services.Episodes;
using Microsoft.Extensions.Logging;
using RedditPodcastPoster.Models.Catalogue;
using RedditPodcastPoster.Models.Episodes;
using RedditPodcastPoster.Models.News;
using RedditPodcastPoster.Models.TvShows;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;

namespace Api.Services.EliminationTerms;

/// <summary>
/// Retroactive application of an added elimination term (RPP #2072). Matches the way <c>PodcastFilter</c> does at
/// index time (lower-cased title or description contains the term), over every stored podcast episode, TV episode and
/// news report, whatever its age. Films are not swept: terms never apply to films. Already removed items are skipped,
/// so a retried sweep carries on where the last one stopped.
/// </summary>
public class EliminationTermSweep(
    IEliminationTermsRepository terms,
    IEpisodeRepository episodes,
    ITvShowEpisodeRepository tvShowEpisodes,
    INewsReportRepository newsReports,
    EpisodeSearchIndexCleanup searchCleanup,
    ILogger<EliminationTermSweep> logger) : IEliminationTermSweep
{
    /// <summary>Items taken out of search together before they are saved as removed.</summary>
    private const int BatchSize = 100;

    /// <summary>The match rule, one definition for the sweep and the count.</summary>
    private static Expression<Func<T, bool>> Mentions<T>(string term) where T : Playable =>
        x => x.Title.ToLower().Contains(term) || x.Description.ToLower().Contains(term);

    public async Task<EliminationTermSweepCounts> Count(string term, CancellationToken cancellationToken) =>
        new(
            await CountLive(
                episodes.GetAllBy(Mentions<Episode>(term), x => new EliminationTermMatch { Removed = x.Removed }),
                cancellationToken),
            await CountLive(
                tvShowEpisodes.GetAllBy(
                    Mentions<TvShowEpisode>(term), x => new EliminationTermMatch { Removed = x.Removed }),
                cancellationToken),
            await CountLive(
                newsReports.GetAllBy(
                    Mentions<NewsReport>(term), x => new EliminationTermMatch { Removed = x.Removed }),
                cancellationToken));

    private static async Task<int> CountLive(
        IAsyncEnumerable<EliminationTermMatch> matches, CancellationToken cancellationToken)
    {
        var live = 0;
        await foreach (var match in matches.WithCancellation(cancellationToken))
        {
            if (!match.Removed)
            {
                live++;
            }
        }

        return live;
    }

    public async Task<EliminationTermSweepCounts?> Sweep(string term, CancellationToken cancellationToken)
    {
        if ((await terms.Get())?.Terms.Contains(term, StringComparer.Ordinal) != true)
        {
            logger.LogWarning(
                "Elimination-term sweep skipped: '{eliminationTerm}' is no longer listed.", term);
            return null;
        }

        var episodeCount = await Remove(
            term,
            episodes.GetAllBy(Mentions<Episode>(term)),
            x => episodes.GetEpisode(x.PodcastId, x.Id),
            x => episodes.Save([x]),
            cancellationToken);
        var tvShowEpisodeCount = await Remove(
            term,
            tvShowEpisodes.GetAllBy(Mentions<TvShowEpisode>(term)),
            x => tvShowEpisodes.GetTvShowEpisode(x.TvShowId, x.Id),
            x => tvShowEpisodes.Save([x]),
            cancellationToken);
        var newsReportCount = await Remove(
            term,
            newsReports.GetAllBy(Mentions<NewsReport>(term)),
            x => newsReports.GetNewsReport(x.NewsOrganisationId, x.Id),
            x => newsReports.Save([x]),
            cancellationToken);

        logger.LogWarning(
            "Elimination-term sweep for '{eliminationTerm}' removed {episodeCount} episodes, {tvShowEpisodeCount} TV episodes and {newsReportCount} news reports.",
            term, episodeCount, tvShowEpisodeCount, newsReportCount);
        return new EliminationTermSweepCounts(episodeCount, tvShowEpisodeCount, newsReportCount);
    }

    private async Task<int> Remove<T>(
        string term,
        IAsyncEnumerable<T> matches,
        Func<T, Task<T?>> read,
        Func<T, Task> save,
        CancellationToken cancellationToken) where T : Playable
    {
        var live = new List<T>();
        await foreach (var match in matches.WithCancellation(cancellationToken))
        {
            if (!match.Removed)
            {
                live.Add(match);
            }
        }

        var removed = 0;
        foreach (var batch in live.Chunk(BatchSize))
        {
            // Search first: a failure leaves the batch unsaved, so the retried sweep finds it again.
            if (!await searchCleanup.DeleteSearchEntries(
                    $"elimination term '{term}'", batch.Select(x => x.Id).ToArray(), cancellationToken))
            {
                throw new InvalidOperationException(
                    $"Elimination-term sweep for '{term}' could not remove search documents.");
            }

            foreach (var match in batch)
            {
                // Read again just before saving, so a change made since the query is not overwritten.
                var item = await read(match);
                if (item is null || item.Removed)
                {
                    continue;
                }

                item.Removed = true;
                await save(item);
                removed++;
                logger.LogWarning(
                    "Removing stored item '{itemId}' ('{itemTitle}') due to match with '{eliminationTerm}'.",
                    item.Id, item.Title, term);
            }
        }

        return removed;
    }
}
