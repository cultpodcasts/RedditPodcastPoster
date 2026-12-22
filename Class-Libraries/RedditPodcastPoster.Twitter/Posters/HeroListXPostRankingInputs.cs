using Microsoft.Extensions.Logging;
using RedditPodcastPoster.PodcastServices.Abstractions.Heroes;

namespace RedditPodcastPoster.Twitter.Posters;

/// <summary>
/// Supplies the hero list to the X post ranker (#1991, S3 of #1947) from the edge hero list through
/// <see cref="IHeroEpisodeReader"/>. When no reader is registered (a host without the edge API client), when the
/// route is absent (404), on any failure, or on a timeout, the hero list is empty and a Warning with the
/// <see cref="Tweeter.RankingInputsLogPrefix"/> prefix is logged (not for "no reader" or 404, which are normal):
/// the run is never stopped. The curator order is not read here; it stays empty until it is wired separately.
/// </summary>
public class HeroListXPostRankingInputs(
    IEnumerable<IHeroEpisodeReader> heroReaders,
    ILogger<HeroListXPostRankingInputs> logger) : IXPostRankingInputs
{
    /// <summary>Longest the hero read may take before the run proceeds with no heroes.</summary>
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

    public Task<IReadOnlyDictionary<Guid, int>> GetCuratorRanks() =>
        Task.FromResult<IReadOnlyDictionary<Guid, int>>(new Dictionary<Guid, int>());
}
