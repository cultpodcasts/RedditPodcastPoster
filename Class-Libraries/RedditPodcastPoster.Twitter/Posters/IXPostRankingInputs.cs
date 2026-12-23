namespace RedditPodcastPoster.Twitter.Posters;

/// <summary>
/// The two inputs the X post ranker takes besides the eligible items (#1947 / #1989). The default
/// implementation is empty, so ranking is by recency only. Later slices supply the curator order (S2) and the
/// Worker hero list (S3). A failure to read either is logged by <see cref="Tweeter"/> and treated as empty:
/// it never stops the run.
/// </summary>
public interface IXPostRankingInputs
{
    /// <summary>Episode ids currently on the hero list.</summary>
    Task<IReadOnlySet<Guid>> GetHeroEpisodeIds();

    /// <summary>Curator rank by episode id (lower posts first).</summary>
    Task<IReadOnlyDictionary<Guid, int>> GetCuratorRanks();
}

/// <summary>No heroes and no curator order: items rank by recency alone.</summary>
public class EmptyXPostRankingInputs : IXPostRankingInputs
{
    public Task<IReadOnlySet<Guid>> GetHeroEpisodeIds() =>
        Task.FromResult<IReadOnlySet<Guid>>(new HashSet<Guid>());

    public Task<IReadOnlyDictionary<Guid, int>> GetCuratorRanks() =>
        Task.FromResult<IReadOnlyDictionary<Guid, int>>(new Dictionary<Guid, int>());
}
