namespace RedditPodcastPoster.PodcastServices.Abstractions.Heroes;

/// <summary>
/// Reads the episode ids currently on the edge hero list (#1991, S3 of #1947). The X post ranker uses it to put
/// heroed items first. An absent route (404) is "no heroes" and returns an empty list; any other failure throws,
/// and the caller treats that as no heroes too.
/// </summary>
public interface IHeroEpisodeReader
{
    Task<IReadOnlyList<Guid>> GetHeroEpisodeIds(CancellationToken cancellationToken = default);
}
