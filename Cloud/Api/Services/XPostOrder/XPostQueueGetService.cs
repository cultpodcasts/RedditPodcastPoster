using Api.Models;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using RedditPodcastPoster.Models.ContentKinds;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using RedditPodcastPoster.SocialPosting.Episodes;
using RedditPodcastPoster.Twitter.Configuration;
using RedditPodcastPoster.Twitter.Posters;

namespace Api.Services.XPostOrder;

/// <summary>
/// The posting queue in default order (#2034): the Tweeter's own candidate sets, <see cref="XPostRanker"/> with the
/// hero list and no curator order, and its daily caps. A query: it reserves no budget and writes nothing. A failure
/// to read the candidates or the day's count fails the query; an unreadable hero list is no heroes, as in a run.
/// </summary>
public class XPostQueueGetService(
    IPodcastEpisodeProvider podcastEpisodeProvider,
    ICataloguePlayableSocialPosts cataloguePlayableSocialPosts,
    IXPostRankingInputs rankingInputs,
    IXDailyPostSpendStore dailyPostSpendStore,
    TimeProvider timeProvider,
    IOptions<TwitterOptions> options,
    ILogger<XPostQueueGetService> logger) : IXPostQueueGetService
{
    public async Task<XPostQueueGetResult> GetAsync(CancellationToken cancellationToken)
    {
        try
        {
            var eligible = (await podcastEpisodeProvider.GetUntweetedPodcastEpisodes(true))
                .Concat(await cataloguePlayableSocialPosts.GetUntweeted());
            var heroIds = await rankingInputs.GetHeroEpisodeIds();
            var ranked = XPostRanker.Rank(eligible, heroIds, new Dictionary<Guid, int>());
            var heroes = ranked.Select(x => heroIds.Contains(x.Episode.Id)).ToArray();
            var postsToday = await dailyPostSpendStore.GetPostsAsync(
                DateOnly.FromDateTime(timeProvider.GetUtcNow().UtcDateTime), cancellationToken);
            var fits = XPostDailyCaps.Fits(heroes, postsToday, options.Value);
            return new XPostQueueGetResult(XPostQueueGetStatus.Ok, ranked
                .Select((x, i) => new XPostQueueEntry(
                    x.Episode.Id,
                    x.ContentKind ?? nameof(ContentKind.Episode),
                    x.Episode.Title,
                    x.Podcast.Name,
                    x.Episode.ReleaseUtc,
                    heroes[i],
                    fits[i]))
                .ToArray());
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failure to get the X post queue.");
            return new XPostQueueGetResult(XPostQueueGetStatus.Failed);
        }
    }
}
