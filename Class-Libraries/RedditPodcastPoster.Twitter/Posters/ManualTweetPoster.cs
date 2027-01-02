using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using RedditPodcastPoster.Models.Episodes;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using RedditPodcastPoster.Twitter.Configuration;
using RedditPodcastPoster.Twitter.Models;

namespace RedditPodcastPoster.Twitter.Posters;

public class ManualTweetPoster(
    ITweetPoster tweetPoster,
    IXDailyPostSpendStore dailyPostSpendStore,
    TimeProvider timeProvider,
    IOptions<TwitterOptions> options,
    ILogger<ManualTweetPoster> logger) : IManualTweetPoster
{
    private readonly TwitterOptions _options = options.Value;

    public async Task<ManualTweetResult> PostTweet(
        PodcastEpisode podcastEpisode,
        Uri? shortUrl,
        bool hasShareImage,
        bool countsTowardsDailyLimit)
    {
        var utcNow = timeProvider.GetUtcNow().UtcDateTime;
        var utcDay = DateOnly.FromDateTime(utcNow);

        if (countsTowardsDailyLimit)
        {
            bool slotReserved;
            try
            {
                // The full cap: the hero reserve (#1993) only holds back the automatic run.
                slotReserved = await dailyPostSpendStore.TryReserveAsync(utcDay, _options.DailyUrlPostCap);
            }
            catch (Exception ex)
            {
                logger.LogError(ex,
                    "{Prefix}: unable to read or write the daily post count; the manual post of id '{EpisodeId}' is not sent (fail closed).",
                    Tweeter.DailySpendGuardLogPrefix, podcastEpisode.Episode.Id);
                return new ManualTweetResult(ManualTweetRefusal.DailyLimitUnavailable, null);
            }

            if (!slotReserved)
            {
                logger.LogWarning(
                    "{Prefix}: the daily limit of {DailyUrlPostCap} URL posts is spent for UTC day {UtcDay}; the manual post of id '{EpisodeId}' is not sent.",
                    Tweeter.DailySpendGuardLogPrefix, _options.DailyUrlPostCap, utcDay.ToString("yyyy-MM-dd"),
                    podcastEpisode.Episode.Id);
                return new ManualTweetResult(ManualTweetRefusal.DailyLimitSpent, null);
            }
        }

        PostTweetResponse response;
        try
        {
            response = await tweetPoster.PostTweet(podcastEpisode, shortUrl, hasShareImage);
        }
        catch
        {
            if (countsTowardsDailyLimit)
            {
                await ReleaseDailySlot(utcDay);
            }

            throw;
        }

        // Same rule as the automatic run: a post that is or may be live keeps its slot and counts for spacing.
        if (!Tweeter.ReleasesDailySlot(response.TweetSendStatus))
        {
            await RecordManualPost(utcNow);
        }
        else if (countsTowardsDailyLimit)
        {
            await ReleaseDailySlot(utcDay);
        }

        return new ManualTweetResult(ManualTweetRefusal.None, response);
    }

    private async Task ReleaseDailySlot(DateOnly utcDay)
    {
        try
        {
            await dailyPostSpendStore.ReleaseAsync(utcDay);
        }
        catch (Exception ex)
        {
            // Leaving the slot reserved over-counts, which is the safe direction for a spend cap.
            logger.LogWarning(ex, "{Prefix}: unable to release a daily slot for UTC day {UtcDay}; it stays counted.",
                Tweeter.DailySpendGuardLogPrefix, utcDay.ToString("yyyy-MM-dd"));
        }
    }

    private async Task RecordManualPost(DateTime utcNow)
    {
        try
        {
            await dailyPostSpendStore.RecordManualPostAsync(utcNow);
        }
        catch (Exception ex)
        {
            // The post is already out; the only loss is that the next automatic post is not delayed.
            logger.LogWarning(ex, "{Prefix}: unable to record the manual post made at {PostedUtc}.",
                Tweeter.SpacingLogPrefix, utcNow.ToString("yyyy-MM-ddTHH:mm:ss'Z'"));
        }
    }
}
