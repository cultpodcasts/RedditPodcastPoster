namespace RedditPodcastPoster.EpisodeLookup.Existence;

/// <inheritdoc />
/// <remarks>
/// One guarded fetch per call. A timeout, an exception or a platform with no source is
/// <see cref="CatalogueExistence.Error"/>, never <see cref="CatalogueExistence.NotFound"/>.
/// </remarks>
public sealed class CatalogueExistenceCheck(
    IEnumerable<ICatalogueExistenceSource> sources,
    ICatalogueRequestGuard requestGuard)
    : ICatalogueExistenceCheck
{
    public async Task<CatalogueExistenceResult> Check(
        string platform, string episodeId, CancellationToken cancellationToken = default)
    {
        var source = sources.FirstOrDefault(x => x.Platform == platform);
        if (source is null)
        {
            return new CatalogueExistenceResult(CatalogueExistence.Error, "no existence source for the platform");
        }

        try
        {
            var result = await requestGuard.Run<CatalogueExistenceResult>(
                platform,
                $"Exists episode='{episodeId}'",
                async token => await source.Exists(episodeId, token),
                cancellationToken);
            return result ?? new CatalogueExistenceResult(CatalogueExistence.Error, "timed out");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // The type only: a client exception message can carry the request, credentials included.
            return new CatalogueExistenceResult(CatalogueExistence.Error, ex.GetType().Name);
        }
    }
}
