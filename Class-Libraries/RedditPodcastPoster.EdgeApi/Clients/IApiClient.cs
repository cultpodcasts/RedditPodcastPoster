namespace RedditPodcastPoster.EdgeApi.Clients;

public interface IApiClient
{
    Task Test();

    Task AppendHeroEpisodes(IReadOnlyList<Guid> episodeIds, CancellationToken cancellationToken = default);

    /// <summary>GET hero-curation/episodes: ids on the hero list; 404 (route not built) is an empty list, other failures throw.</summary>
    Task<IReadOnlyList<Guid>> GetHeroEpisodeIds(CancellationToken cancellationToken = default);
}
