namespace RedditPodcastPoster.EpisodeLookup.Existence;

/// <summary>
/// The clearing-house's exists-by-id use case (#1935). See <c>RedditPodcastPoster.EpisodeLookup/README.md</c>.
/// </summary>
public interface ICatalogueExistenceCheck
{
    Task<CatalogueExistenceResult> Check(string platform, string episodeId, CancellationToken cancellationToken = default);
}
