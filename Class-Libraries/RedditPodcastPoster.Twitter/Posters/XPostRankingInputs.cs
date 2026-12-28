using Microsoft.Extensions.Logging;
using RedditPodcastPoster.Models.Social;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using RedditPodcastPoster.PodcastServices.Abstractions.Heroes;

namespace RedditPodcastPoster.Twitter.Posters;

/// <summary>
/// Supplies the X post ranker's two inputs: the hero list from the edge through <see cref="IHeroEpisodeReader"/>
/// (#1991) and the curator's saved posting order from <see cref="IXPostCuratorOrderStore"/> (#2032). When either
/// source is not registered, has nothing (no hero route, no saved order), fails or times out, that input is empty,
/// so ranking falls back to the default and the run is never stopped. A failure is logged as a Warning with the
/// <see cref="Tweeter.RankingInputsLogPrefix"/> prefix.
/// </summary>
public class XPostRankingInputs(
    IEnumerable<IHeroEpisodeReader> heroReaders,
    IEnumerable<IXPostCuratorOrderStore> curatorOrderStores,
    ILogger<XPostRankingInputs> logger) : IXPostRankingInputs
{
    /// <summary>Longest either read may take before the run proceeds without that input.</summary>
    public static readonly TimeSpan ReadTimeout = TimeSpan.FromSeconds(10);

    public async Task<IReadOnlySet<Guid>> GetHeroEpisodeIds()
    {
        var reader = heroReaders.FirstOrDefault();
        if (reader == null)
        {
            return new HashSet<Guid>();
        }

        try
        {
            using var timeout = new CancellationTokenSource(ReadTimeout);
            var ids = await reader.GetHeroEpisodeIds(timeout.Token);
            return ids.ToHashSet();
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "{Prefix}: unable to read the hero list; ranking without heroes.",
                Tweeter.RankingInputsLogPrefix);
            return new HashSet<Guid>();
        }
    }

    public async Task<IReadOnlyDictionary<Guid, int>> GetCuratorRanks()
    {
        var store = curatorOrderStores.FirstOrDefault();
        if (store == null)
        {
            return new Dictionary<Guid, int>();
        }

        try
        {
            using var timeout = new CancellationTokenSource(ReadTimeout);
            return XPostCuratorOrderRanks.ToRanks(await store.Get(timeout.Token));
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "{Prefix}: unable to read the curator order; ranking without it.",
                Tweeter.RankingInputsLogPrefix);
            return new Dictionary<Guid, int>();
        }
    }
}
