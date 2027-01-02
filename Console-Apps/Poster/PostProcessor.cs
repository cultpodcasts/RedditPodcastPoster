using Microsoft.Azure.Cosmos.Linq;
using Microsoft.Extensions.Logging;
using RedditPodcastPoster.Bluesky.Managers;
using RedditPodcastPoster.Bluesky.Models;
using RedditPodcastPoster.Bluesky.Posters;
using RedditPodcastPoster.SocialPosting.Episodes;
using RedditPodcastPoster.ContentPublisher.Publishers;
using RedditPodcastPoster.Models.Episodes;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using RedditPodcastPoster.Twitter.Dtos;
using RedditPodcastPoster.Twitter.Models;
using RedditPodcastPoster.Twitter.Posters;
using RedditPodcastPoster.UrlShortening.Services;

namespace Poster;

public class PostProcessor(
    IPodcastRepository repository,
    IEpisodeRepository episodeRepository,
    ITweeter tweeter,
    IHomepagePublisher contentPublisher,
    IManualTweetPoster tweetPoster,
    IBlueskyPoster blueSkyPoster,
    IBlueskyPostManager blueskyPostManager,
    IShortnerService shortnerService,
    IPodcastEpisodeProvider podcastEpisodeProvider,
    ILogger<PostProcessor> logger)
{
    public async Task Process(PostRequest request)
    {
        if (!request.SkipReddit)
        {
            logger.LogInformation(
                "Reddit posting is retired; skipping Reddit post path (use --skip-reddit to silence).");
        }

        if (!request.SkipPublish)
        {
            await Publish();
        }

        if (!request.SkipTweet || !request.SkipBluesky)
        {
            await PostToSocial(request);
        }
    }

    private async Task Publish()
    {
        await contentPublisher.PublishHomepage();
    }

    private async Task PostToSocial(PostRequest request)
    {
        if (request.EpisodeId.HasValue)
        {
            var episode = await episodeRepository.GetBy(x => x.Id == request.EpisodeId.Value);
            if (episode == null)
            {
                throw new ArgumentException($"Episode with id '{request.EpisodeId.Value}' not found.");
            }

            var selectedPodcast = await repository.GetPodcast(episode.PodcastId);
            if (selectedPodcast == null || selectedPodcast.Removed == true)
            {
                throw new ArgumentException($"Podcast with id '{episode.PodcastId}' not found for episode-id '{request.EpisodeId.Value}' (Removed='{selectedPodcast?.Removed}').");
            }

            var podcastEpisode = new PodcastEpisode(selectedPodcast, episode);

            var shortnerResult = await shortnerService.Write(podcastEpisode);
            if (!shortnerResult.Success)
            {
                logger.LogError("Unsuccessful shortening-url.");
            }

            if (!request.SkipTweet)
            {
                await TweetEpisode(request, podcastEpisode, shortnerResult.Url, shortnerResult.HasShareImage);
            }

            if (!request.SkipBluesky)
            {
                await PostBluesky(podcastEpisode, shortnerResult.Url, shortnerResult.HasShareImage);
            }
        }
        else
        {
            if (!string.IsNullOrWhiteSpace(request.PodcastName) || request.PodcastId.HasValue)
            {
                Guid podcastId;
                if (!string.IsNullOrWhiteSpace(request.PodcastName))
                {
                    var podcasts = await repository.GetAllBy(x =>
                        (!x.Removed.IsDefined() || x.Removed == null || x.Removed == false) &&
                        x.Name.Contains(request.PodcastName, StringComparison.InvariantCultureIgnoreCase)
                    ).ToArrayAsync();
                    if (podcasts.Any())
                    {
                        if (podcasts.Length > 1)
                        {
                            podcasts = podcasts.Where(x => x.IndexAllEpisodes || x.EpisodeIncludeTitleRegex != "")
                                .ToArray();
                        }

                        if (!podcasts.Any())
                        {
                            throw new InvalidOperationException(
                                $"Podcast with name '{request.PodcastName}' not found that could have unposted episodes.");
                        }

                        podcastId = podcasts.First().Id;
                    }
                    else
                    {
                        throw new InvalidOperationException($"Podcast with name '{request.PodcastName}' not found");
                    }
                }
                else
                {
                    podcastId = request.PodcastId!.Value;
                }

                if (!request.SkipTweet)
                {
                    var untweetedPodcastEpisodes =
                        await podcastEpisodeProvider.GetUntweetedPodcastEpisodes(podcastId);
                    var mostRecent = untweetedPodcastEpisodes.OrderByDescending(x => x.Episode.Release)
                        .FirstOrDefault();
                    if (mostRecent != null)
                    {
                        var shortnerResult = await shortnerService.Write(mostRecent);
                        if (!shortnerResult.Success)
                        {
                            logger.LogError("Unsuccessful shortening-url.");
                        }

                        await TweetEpisode(request, mostRecent, shortnerResult.Url, shortnerResult.HasShareImage);
                    }
                }

                if (!request.SkipBluesky)
                {
                    var unPostedPodcastEpisodes =
                        await podcastEpisodeProvider.GetBlueskyReadyPodcastEpisodes(podcastId);
                    var mostRecent = unPostedPodcastEpisodes.OrderByDescending(x => x.Episode.Release)
                        .FirstOrDefault();
                    if (mostRecent != null)
                    {
                        var shortnerResult = await shortnerService.Write(mostRecent);
                        if (!shortnerResult.Success)
                        {
                            logger.LogError("Unsuccessful shortening-url.");
                        }

                        await PostBluesky(mostRecent, shortnerResult.Url, shortnerResult.HasShareImage);
                    }
                }
            }
            else
            {
                if (!request.SkipTweet)
                {
                    await tweeter.Tweet(true);
                }

                if (!request.SkipBluesky)
                {
                    await blueskyPostManager.Post(true);
                }
            }
        }
    }

    private async Task PostBluesky(PodcastEpisode podcastEpisode, Uri? shortUrl, bool hasShareImage = false)
    {
        var result = await blueSkyPoster.Post(podcastEpisode, shortUrl, hasShareImage);
        if (result != BlueskySendStatus.Success)
        {
            logger.LogError("Error sending bluesky post. Reason: '{reason}'.", result);
        }
    }

    private async Task TweetEpisode(PostRequest request, PodcastEpisode podcastEpisode, Uri? shortUrl,
        bool hasShareImage = false)
    {
        var manualPost = await tweetPoster.PostTweet(podcastEpisode, shortUrl, hasShareImage, !request.UncountedTweet);
        if (manualPost.Response is not { } result)
        {
            logger.LogError(manualPost.Refusal == ManualTweetRefusal.DailyLimitSpent
                ? "Tweet not sent: today's X posting limit is spent. Use --uncounted-tweet to send it without counting it."
                : "Tweet not sent: today's X posting limit could not be checked.");
            return;
        }

        if (result.TweetSendStatus != TweetSendStatus.Sent)
        {
            switch (result.TweetSendStatus)
            {
                case TweetSendStatus.DuplicateForbidden:
                    logger.LogError("Forbidden to send duplicate-tweet");
                    break;
                case TweetSendStatus.TooManyRequests:
                    logger.LogError("Too many twitter requests");
                    break;
                case TweetSendStatus.PaymentRequired:
                    logger.LogError("X credits depleted (402 Payment Required); tweet not sent.");
                    break;
                case TweetSendStatus.AuthenticationFailed:
                    logger.LogError("X rejected the credentials (401/403); tweet not sent.");
                    break;
                case TweetSendStatus.ServerError:
                    logger.LogError("X answered with a server error (5xx); tweet may not have been sent.");
                    break;
                case TweetSendStatus.Timeout:
                    logger.LogError("The request to X timed out; the tweet may have been accepted. Check the account before retrying.");
                    break;
                case TweetSendStatus.SentNotSaved:
                    logger.LogError("Tweet was sent but the episode could not be saved as tweeted; it may be tweeted again.");
                    break;
                case TweetSendStatus.Failed:
                    logger.LogError("Failed to send tweet.");
                    break;
                default:
                    logger.LogError("Unknown tweet-send response '{result}'.", result.ToString());
                    break;
            }
        }
    }
}
