using Microsoft.Extensions.Logging;
using RedditPodcastPoster.Models.TvShows;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;

namespace RedditPodcastPoster.EntitySearchIndexer.D1Search;

/// <summary>
/// Re-sends a TV show's episodes to the D1 search index after the show's belongs-to-news-org facet changed (#1414).
/// A curator PATCH that sets or clears <c>TvShow.NewsOrganisationId</c> changes no episode <c>_ts</c>, so the drip never
/// re-sends those episodes; without this the <c>newsOrganisationId</c> of the show's documents stays stale until an
/// unrelated edit. The push is synchronous (the caller waits) and goes through <see cref="ID1SearchSyncClient"/>, so a
/// batch the Worker does not confirm is queued for the retry job (#1709), which rebuilds the document from the catalogue
/// and therefore carries the then-current facet.
/// </summary>
public interface ID1SearchTvShowRepush
{
    /// <summary>
    /// Upserts every eligible episode of <paramref name="show"/> with the show's current <c>NewsOrganisationId</c>
    /// (null clears it). <b>Never throws</b> for a D1, network or Cosmos failure: the outcome is returned and logged, so a
    /// failed push can never lose or fail the curator's saved change. Only cancellation propagates.
    /// </summary>
    Task<D1SearchTvShowRepushResult> Repush(TvShow show, CancellationToken cancellationToken);
}

/// <param name="Episodes">Eligible episodes sent (removed or parent-removed episodes are not in the index and are skipped).</param>
/// <param name="Failed">Documents the Worker did not confirm; each is queued for the retry job.</param>
/// <param name="NotSent">
/// The episodes could not be read, a document could not be built, or the send threw, so the push did not happen and
/// nothing could be queued for the retry job. The reconcile does <b>not</b> repair this: a facet change moves no episode
/// <c>_ts</c>, so only a full rebuild fixes D1 until facet drift is detected (follow-up ticket); the error is logged.
/// </param>
public sealed record D1SearchTvShowRepushResult(int Episodes, int Failed, bool NotSent = false)
{
    public bool Succeeded => Failed == 0 && !NotSent;
    public static D1SearchTvShowRepushResult Empty { get; } = new(0, 0);
}

public sealed class D1SearchTvShowRepush(
    ITvShowEpisodeRepository tvShowEpisodeRepository,
    ID1SearchSyncClient syncClient,
    D1SearchConnection connection,
    ILogger<D1SearchTvShowRepush> logger) : ID1SearchTvShowRepush
{
    /// <summary>A show with more episodes than this still re-pushes synchronously, with a Warning (#1414 design call).</summary>
    public const int LargeShowThreshold = 300;

    public async Task<D1SearchTvShowRepushResult> Repush(TvShow show, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(show);
        if (!connection.SendNewsOrganisationId)
        {
            // Deploy gate off (#1414): the writer would strip the field, so sending would only rewrite unchanged documents.
            logger.LogInformation(
                "D1 search facet re-push skipped for TV show '{ShowId}': d1Search:SendNewsOrganisationId is off.",
                show.Id);
            return D1SearchTvShowRepushResult.Empty;
        }

        try
        {
            var documents = new List<D1SearchDocument>();
            await foreach (var episode in tvShowEpisodeRepository.GetByTvShowId(show.Id)
                               .WithCancellation(cancellationToken))
            {
                if (!D1SearchEligibility.ShouldExclude(episode))
                {
                    documents.Add(D1SearchDocuments.For(episode, show.NewsOrganisationId));
                }
            }

            if (documents.Count == 0)
            {
                return D1SearchTvShowRepushResult.Empty;
            }

            if (documents.Count > LargeShowThreshold)
            {
                logger.LogWarning(
                    "D1 search facet re-push: TV show '{ShowId}' has {Count} eligible episode(s), more than {Threshold}; " +
                    "re-pushing synchronously in batches of {Batch}.",
                    show.Id, documents.Count, LargeShowThreshold, D1SearchIndexWriter.MaxUpsertsPerRequest);
            }

            var result = await syncClient.UpsertDocuments(documents, cancellationToken);
            if (!result.Succeeded)
            {
                logger.LogWarning(
                    "D1 search facet re-push: {Failed} of {Count} episode document(s) of TV show '{ShowId}' were not " +
                    "confirmed; they are queued for the retry job and the change is saved (#1414).",
                    result.Failures.Count, documents.Count, show.Id);
            }

            return new D1SearchTvShowRepushResult(documents.Count, result.Failures.Count);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            logger.LogError(ex,
                "D1 search facet re-push: could not read, build or send the episodes of TV show '{ShowId}'; the change is saved " +
                "but D1 keeps the old newsOrganisationId until a full rebuild (reconcile does not detect it) (#1414).",
                show.Id);
            return new D1SearchTvShowRepushResult(0, 0, NotSent: true);
        }
    }
}
