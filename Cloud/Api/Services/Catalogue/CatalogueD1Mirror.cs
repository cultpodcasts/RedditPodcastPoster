using Microsoft.Extensions.Logging;
using RedditPodcastPoster.EntitySearchIndexer.D1Search;

namespace Api.Services.Catalogue;

/// <summary>
/// D1 mirror of the Azure-only <c>IPlayableSearchDocumentSwap</c> for the catalogue move and attach services (#1875):
/// news-report show moves and clears, episode to news / film / TV attaches. The Azure swap stays the gate for the
/// move; this runs beside it and never throws. A failed D1 push is logged at Error and queued for retry by
/// <see cref="ID1SearchSyncClient"/> (#1709), and the move outcome is unchanged. It uses
/// <see cref="CancellationToken.None"/> so a cancelled request cannot stop the move before the source-row delete; the
/// client bounds each send itself. Log message prefix <c>D1 search sync failed</c> is stable.
/// </summary>
public static class CatalogueD1Mirror
{
    public static async Task UpsertAsync(
        ID1SearchSyncClient d1SearchSync,
        ILogger logger,
        string method,
        IReadOnlyCollection<D1SearchDocument> documents)
    {
        if (documents.Count == 0)
        {
            return;
        }

        try
        {
            var result = await d1SearchSync.UpsertDocuments(documents, CancellationToken.None);
            if (!result.Succeeded)
            {
                logger.LogError(
                    "{method}: D1 search sync failed upserting {count} document(s) ({failures} failure(s)); the move is unaffected. " +
                    "Retry is tracked in #1709.",
                    method, documents.Count, result.Failures.Count);
            }
        }
        catch (Exception ex)
        {
            logger.LogError(ex,
                "{method}: D1 search sync failed upserting {count} document(s); the move is unaffected.",
                method, documents.Count);
        }
    }

    public static async Task DeleteAsync(
        ID1SearchSyncClient d1SearchSync,
        ILogger logger,
        string method,
        IReadOnlyCollection<Guid> ids)
    {
        if (ids.Count == 0)
        {
            return;
        }

        try
        {
            var result = await d1SearchSync.DeleteDocuments(
                ids.Select(id => id.ToString()).ToArray(), CancellationToken.None);
            if (!result.Succeeded)
            {
                logger.LogError(
                    "{method}: D1 search sync failed deleting {count} document(s) ({failures} failure(s)); the move is unaffected. " +
                    "Retry is tracked in #1709.",
                    method, ids.Count, result.Failures.Count);
            }
        }
        catch (Exception ex)
        {
            logger.LogError(ex,
                "{method}: D1 search sync failed deleting {count} document(s); the move is unaffected.",
                method, ids.Count);
        }
    }
}
