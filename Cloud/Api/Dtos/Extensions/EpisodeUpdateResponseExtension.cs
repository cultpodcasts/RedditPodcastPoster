using Api.Models;
using RedditPodcastPoster.Twitter.Models;

namespace Api.Dtos.Extensions;

public static class EpisodeUpdateResponseExtension
{
    public static EpisodeUpdateResponse ToDto(this EpisodeUpdateOutcome outcome)
    {
        return new EpisodeUpdateResponse
        {
            TweetDeleted = outcome.TweetDeleted,
            TweetDeleteFailure = outcome.TweetRemoveState switch
            {
                null => null,
                RemoveTweetState.TooManyRequests => Dtos.TweetDeleteFailure.TooManyRequests,
                _ => Dtos.TweetDeleteFailure.Failed
            },
            TweetPostId = outcome.TweetPostId,
            BlueskyPostDeleted = outcome.BlueskyPostDeleted,
            SearchIndexerState = outcome.SearchIndexer?.ToDto(),
            NoChange = outcome.NoChange ? true : null
        };
    }
}
