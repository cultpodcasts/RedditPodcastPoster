using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using RedditPodcastPoster.SocialPosting;
using RedditPodcastPoster.SocialPosting.Episodes;
using RedditPodcastPoster.Models.Episodes;
using RedditPodcastPoster.Twitter.Configuration;
using RedditPodcastPoster.Twitter.Models;
using RedditPodcastPoster.UrlShortening.Extensions;
using RedditPodcastPoster.UrlShortening.Services;

namespace RedditPodcastPoster.Twitter.Posters;

public class Tweeter(
    ITweetPoster tweetPoster,
    IPodcastEpisodeProvider podcastEpisodeProvider,
    IShortnerService shortnerService,
    ICataloguePlayableSocialPosts cataloguePlayableSocialPosts,
    IXDailyPostSpendStore dailyPostSpendStore,
    IXPostRankingInputs rankingInputs,
    TimeProvider timeProvider,
    IOptions<TwitterOptions> options,
    ILogger<Tweeter> logger)
    : ITweeter
{
    /// <summary>Stable log prefix for the daily spend guard (#1203); App Insights keys off it. Do not reword.</summary>
    public const string DailySpendGuardLogPrefix = "X daily spend guard";

    /// <summary>Stable log prefix for ranking-input read failures (#1989); App Insights keys off it. Do not reword.</summary>
    public const string RankingInputsLogPrefix = "X post ranking";

    /// <summary>Stable log prefix for the hero-reserve rule (#1993); App Insights keys off it. Do not reword.</summary>
    public const string BudgetLogPrefix = "X post budget";

    /// <summary>Stable log prefix for the spread of automatic posts over the day (#2268). Do not reword.</summary>
    public const string SpacingLogPrefix = "X post spacing";

    private readonly TwitterOptions _options = options.Value;

    public async Task Tweet(
        bool youTubeRefreshed,
        IReadOnlyList<PodcastEpisode>? preloadedRecentCandidates = null)
    {
        IEnumerable<PodcastEpisode> untweeted;
        try
        {
            untweeted = await podcastEpisodeProvider.GetUntweetedPodcastEpisodes(
                youTubeRefreshed,
                preloadedRecentCandidates);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failure to find podcast-episode.");
            throw;
        }

        var podcastCandidates = untweeted.ToArray();
        var run = new SocialPostRunBudget(_options.MaxPosts, _options.MaxFailures, "tweet run", logger);
        if (podcastCandidates.Length == 0)
        {
            logger.LogWarning(
                "Tweet posting skipped podcast episodes because no candidates were returned from the provider. youTubeRefreshed: {youTubeRefreshed}.",
                youTubeRefreshed);
        }

        // Podcast episodes and catalogue playables (TV episodes, news reports, films) are ranked together (#1989, D5)
        // and share the same max-posts, failure and daily-spend budgets. The catalogue is read on every run so that
        // a newer catalogue item can outrank an older podcast episode.
        IReadOnlyList<PodcastEpisode> catalogueUntweeted;
        try
        {
            catalogueUntweeted = await cataloguePlayableSocialPosts.GetUntweeted() ?? [];
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failure to find untweeted TV episodes, news reports or films.");
            catalogueUntweeted = [];
        }

        var catalogueCount = catalogueUntweeted.Count;
        var heroEpisodeIds = await ReadHeroEpisodeIds();
        var ranked = XPostRanker.Rank(
            podcastCandidates.Concat(catalogueUntweeted),
            heroEpisodeIds,
            await ReadCuratorRanks());
        var nonHeroCap = NonHeroDailyCap();

        if (ranked.Count > 0)
        {
            // Warning (same as Bluesky): Information is often adaptive-sampled away in App Insights, which
            // made Dec 2026 usage-cap recovery look like a silent no-op (#1631).
            logger.LogWarning(
                "Tweet posting run started with {candidateCount} candidate episodes. Max-posts: {maxPosts}, Max-failures: {maxFailures}.",
                ranked.Count,
                _options.MaxPosts,
                _options.MaxFailures);

            foreach (var item in ranked)
            {
                if (!await TryTweet(item, run, heroEpisodeIds.Contains(item.Episode.Id) ? _options.DailyUrlPostCap : nonHeroCap))
                {
                    break;
                }
            }
        }

        LogTweetRunCompleted(run, podcastCandidates.Length, catalogueCount);
    }

    /// <summary>
    /// The daily cap a non-hero item reserves against: <c>DailyUrlPostCap - K</c> (#1993). With K = 0 (default) it is
    /// the full cap, so nothing changes. The last K slots are therefore reachable only by heroes; the persisted count
    /// is the only state needed, so no extra counter is stored.
    /// </summary>
    private int NonHeroDailyCap()
    {
        var reserve = _options.HeroReserveSlots;
        if (reserve < 0)
        {
            logger.LogWarning(
                "{Prefix}: HeroReserveSlots is {HeroReserveSlots}, which is negative; treating it as 0 (no hero reserve).",
                BudgetLogPrefix, reserve);
        }

        return XPostDailyCaps.NonHero(_options);
    }

    private async Task<IReadOnlySet<Guid>> ReadHeroEpisodeIds()
    {
        try
        {
            return await rankingInputs.GetHeroEpisodeIds() ?? new HashSet<Guid>();
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "{Prefix}: unable to read the hero list; ranking without heroes.",
                RankingInputsLogPrefix);
            return new HashSet<Guid>();
        }
    }

    private async Task<IReadOnlyDictionary<Guid, int>> ReadCuratorRanks()
    {
        try
        {
            return await rankingInputs.GetCuratorRanks() ?? new Dictionary<Guid, int>();
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "{Prefix}: unable to read the curator order; ranking without it.",
                RankingInputsLogPrefix);
            return new Dictionary<Guid, int>();
        }
    }

    private void LogTweetRunCompleted(SocialPostRunBudget run, int podcastCandidateCount, int catalogueCount)
    {
        var candidateCount = podcastCandidateCount + catalogueCount;
        if (run.Posts == 0)
        {
            logger.LogWarning(
                "Tweet posting run completed with zero posts. Candidate-count: {candidateCount}, failures: {failures}.",
                candidateCount,
                run.Failures);
        }
        else
        {
            logger.LogWarning(
                "Tweet posting run completed. Posts: {posts}, candidate-count: {candidateCount}, failures: {failures}.",
                run.Posts,
                candidateCount,
                run.Failures);
        }
    }

    /// <summary>
    /// Sends one candidate. Returns false when the run must stop: the post cap was reached, the
    /// failure cap was reached, or X refused for a reason that applies to every candidate
    /// (rate limit, depleted credits, rejected credentials). A run-wide refusal leaves the
    /// candidate with <c>Tweeted=false</c> so it is tried again on the next run.
    /// </summary>
    private async Task<bool> TryTweet(PodcastEpisode podcastEpisode, SocialPostRunBudget run, int dailyCap)
    {
        if (!run.TryReserve())
        {
            return false;
        }

        // Spacing (#2268): automatic posts are spread over the day, one per window of 24 hours / DailyUrlPostCap. The
        // claim is given back, like the budget slot, if no post went out.
        var utcNow = timeProvider.GetUtcNow().UtcDateTime;
        DateTime? nextDue;
        try
        {
            nextDue = await dailyPostSpendStore.ClaimAutomaticPostAsync(utcNow, _options.DailyUrlPostCap);
        }
        catch (Exception ex)
        {
            logger.LogError(ex,
                "{Prefix}: unable to read or write the time of the last automatic post; stopping tweet run without posting (fail closed).",
                DailySpendGuardLogPrefix);
            run.Stop();
            return false;
        }

        if (nextDue != null)
        {
            // Warning: the hosts filter this category below Warning, and this is why most hourly runs post nothing.
            logger.LogWarning(
                "{Prefix}: no automatic post is due before {NextDueUtc} ({DailyUrlPostCap} posts are spread over each UTC day); stopping tweet run. {ContentKind} with id '{EpisodeId}' is left untweeted.",
                SpacingLogPrefix, nextDue.Value.ToString("yyyy-MM-ddTHH:mm:ss'Z'"), _options.DailyUrlPostCap,
                podcastEpisode.ContentKind ?? "episode", podcastEpisode.Episode.Id);
            run.Stop();
            return false;
        }

        // Daily spend guard (#1203): every X post carries a URL and is billed at the Create-with-URL price, so a
        // slot of the persisted per-UTC-day budget is reserved before the send and given back if no post went out.
        var utcDay = DateOnly.FromDateTime(utcNow);
        bool slotReserved;
        try
        {
            slotReserved = await dailyPostSpendStore.TryReserveAsync(utcDay, dailyCap);
        }
        catch (Exception ex)
        {
            logger.LogError(ex,
                "{Prefix}: unable to read or write the daily post count; stopping tweet run without posting (fail closed).",
                DailySpendGuardLogPrefix);
            await ReleaseAutomaticPost(utcNow);
            run.Stop();
            return false;
        }

        if (!slotReserved)
        {
            await ReleaseAutomaticPost(utcNow);
        }

        if (!slotReserved && dailyCap < _options.DailyUrlPostCap)
        {
            // A non-hero stopped at the reserve line (or the day is full): the rest of the ranked list is non-hero too,
            // because heroes rank first, so the run stops. The item stays untweeted and carries over (D4).
            // Warning: the hosts filter this category below Warning, and this also stands for a full day.
            logger.LogWarning(
                "{Prefix}: non-hero limit of {NonHeroCap} URL posts reached for UTC day {UtcDay} ({HeroReserveSlots} of {DailyUrlPostCap} slots are reserved for heroes); stopping tweet run. {ContentKind} with id '{EpisodeId}' is left untweeted and retried when the budget allows.",
                BudgetLogPrefix, dailyCap, utcDay.ToString("yyyy-MM-dd"), _options.HeroReserveSlots,
                _options.DailyUrlPostCap, podcastEpisode.ContentKind ?? "episode", podcastEpisode.Episode.Id);
            run.Stop();
            return false;
        }

        if (!slotReserved)
        {
            logger.LogWarning(
                "{Prefix}: daily budget of {DailyBudgetDollars} dollars ({DailyUrlPostCap} URL posts at {UrlPostCostDollars} dollars each) is spent for UTC day {UtcDay}; stopping tweet run. {ContentKind} with id '{EpisodeId}' is left untweeted and retried when the budget allows.",
                DailySpendGuardLogPrefix, _options.DailyBudgetDollars, _options.DailyUrlPostCap,
                _options.UrlPostCostDollars, utcDay.ToString("yyyy-MM-dd"), podcastEpisode.ContentKind ?? "episode",
                podcastEpisode.Episode.Id);
            run.Stop();
            return false;
        }

        try
        {
            Uri? shortUrl;
            var hasShareImage = false;
            if (podcastEpisode.IsCataloguePlayable)
            {
                // The KV short link is podcast-shaped ({podcastSafeName}/{episodeId}); link to the kind route instead.
                shortUrl = CataloguePlayableSiteLink.For(podcastEpisode);
            }
            else
            {
                var shortnerResult = await shortnerService.Write(podcastEpisode);
                if (!shortnerResult.Success)
                {
                    logger.LogError("Unsuccessful shortening-url.");
                }

                shortUrl = shortnerResult.Url;
                hasShareImage = shortnerResult.HasShareImage;
            }

            var tweetStatus = await tweetPoster.PostTweet(podcastEpisode, shortUrl, hasShareImage);
            // Single policy table: count live posts first, then stop when the status forbids continuing.
            if (CountsAsPosted(tweetStatus.TweetSendStatus))
            {
                run.RecordSent();
            }

            if (ReleasesDailySlot(tweetStatus.TweetSendStatus))
            {
                await ReleaseDailySlot(utcDay);
                await ReleaseAutomaticPost(utcNow);
            }

            if (StopsRun(tweetStatus.TweetSendStatus))
            {
                LogRunStopped(tweetStatus.TweetSendStatus, podcastEpisode);
                run.Stop();
                return false;
            }

            if (tweetStatus.TweetSendStatus == TweetSendStatus.Sent)
            {
                return true;
            }

            if (IsResolvedSkip(tweetStatus.TweetSendStatus))
            {
                logger.LogInformation(
                    "Skipping {ContentKind} with id '{EpisodeId}' after {Status}; it is already resolved and does not count against the post or failure budget.",
                    podcastEpisode.ContentKind ?? "episode", podcastEpisode.Episode.Id,
                    tweetStatus.TweetSendStatus);
                run.RecordSkip();
                return true;
            }

            return run.RecordFailure();
        }
        catch (Exception ex)
        {
            await ReleaseDailySlot(utcDay);
            await ReleaseAutomaticPost(utcNow);
            logger.LogError(ex,
                "Unable to tweet {ContentKind} with id '{EpisodeId}' with title '{EpisodeTitle}' from parent with id '{PodcastId}' and name '{PodcastName}'.",
                podcastEpisode.ContentKind ?? "episode", podcastEpisode.Episode.Id, podcastEpisode.Episode.Title,
                podcastEpisode.Podcast.Id, podcastEpisode.Podcast.Name);
            return run.RecordFailure();
        }
    }

    /// <summary>
    /// Statuses where no billed post went out, so the reserved daily slot is given back. A post that is or may be
    /// live (sent, sent but unsaved, server error, timeout) keeps its slot: the guard errs towards not overspending.
    /// </summary>
    public static bool ReleasesDailySlot(TweetSendStatus status) =>
        status is not (TweetSendStatus.Sent or TweetSendStatus.SentNotSaved or TweetSendStatus.ServerError
            or TweetSendStatus.Timeout);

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
                DailySpendGuardLogPrefix, utcDay.ToString("yyyy-MM-dd"));
        }
    }

    private async Task ReleaseAutomaticPost(DateTime claimedUtc)
    {
        try
        {
            await dailyPostSpendStore.ReleaseAutomaticPostAsync(claimedUtc);
        }
        catch (Exception ex)
        {
            // Leaving the claim only delays the next automatic post, which is the safe direction.
            logger.LogWarning(ex, "{Prefix}: unable to release the automatic post claimed at {ClaimedUtc}.",
                SpacingLogPrefix, claimedUtc.ToString("yyyy-MM-ddTHH:mm:ss'Z'"));
        }
    }

    /// <summary>Statuses that mean a post is (or may be) live on X and counts toward MaxPosts.</summary>
    public static bool CountsAsPosted(TweetSendStatus status) =>
        status is TweetSendStatus.Sent or TweetSendStatus.SentNotSaved;

    /// <summary>
    /// Statuses that mean no further post should be attempted in this run: account-wide refusals,
    /// uncertain timeouts, or a live post whose tweeted state could not be saved (#1205).
    /// </summary>
    public static bool StopsRun(TweetSendStatus status) =>
        status is TweetSendStatus.TooManyRequests or TweetSendStatus.PaymentRequired
            or TweetSendStatus.AuthenticationFailed or TweetSendStatus.ServerError or TweetSendStatus.Timeout
            or TweetSendStatus.SentNotSaved;

    /// <summary>
    /// The document is already persisted as done, so the candidate is a skip, not a failure
    /// and not a sent post. <see cref="TweetSendStatus.Untweetable"/> never reaches X.
    /// </summary>
    public static bool IsResolvedSkip(TweetSendStatus status) =>
        status is TweetSendStatus.Untweetable or TweetSendStatus.DuplicateForbidden;

    private void LogRunStopped(TweetSendStatus status, PodcastEpisode podcastEpisode)
    {
        var reason = status switch
        {
            TweetSendStatus.PaymentRequired => "X credits depleted (402 Payment Required or usage-capped)",
            TweetSendStatus.AuthenticationFailed => "X rejected the credentials (401/403)",
            TweetSendStatus.ServerError => "X answered with a server error (5xx)",
            TweetSendStatus.Timeout => "The request to X timed out (the post may have been accepted)",
            TweetSendStatus.SentNotSaved => "A post was accepted by X but could not be saved as tweeted",
            _ => "X rate limit reached (429 Too Many Requests)"
        };
        logger.LogWarning(
            "{Reason}; stopping tweet run. {ContentKind} with id '{EpisodeId}' is {Outcome}.",
            reason, podcastEpisode.ContentKind ?? "episode", podcastEpisode.Episode.Id,
            status == TweetSendStatus.SentNotSaved
                ? "live on X but not recorded as tweeted; check it before the next run"
                : "left untweeted and retried next run");
    }
}
