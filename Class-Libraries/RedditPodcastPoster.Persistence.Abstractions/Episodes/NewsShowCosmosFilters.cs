using System.Linq.Expressions;
using RedditPodcastPoster.Models.News;

namespace RedditPodcastPoster.Persistence.Abstractions.Episodes;

/// <summary>
/// Cosmos LINQ predicates for news shows' YouTube channels (#1616). A news show holds a channel as its main
/// <c>indexing.youTubeChannelId</c> or as one of its own <c>additionalYouTubeChannels[]</c>, so every owner lookup,
/// uniqueness check and channel-wide claim check that finds a news show by channel must use
/// <see cref="HoldsYouTubeChannel"/> (or <see cref="OtherHoldsYouTubeChannel"/>) and not match the main channel alone.
/// </summary>
public static class NewsShowCosmosFilters
{
    /// <summary>
    /// The news show holds <paramref name="channelId"/> as its main channel or as one of its additional channels
    /// (whole channel or playlist-scoped; callers that care about channel-wide claims check that in memory).
    /// </summary>
    public static Expression<Func<NewsShow, bool>> HoldsYouTubeChannel(string channelId) =>
        x => (x.Indexing != null && x.Indexing.YouTubeChannelId == channelId) ||
             (x.AdditionalYouTubeChannels != null &&
              x.AdditionalYouTubeChannels.Any(c => c.YouTubeChannelId == channelId));

    /// <summary>
    /// <see cref="HoldsYouTubeChannel"/> for any news show other than <paramref name="excludedId"/> (the show
    /// being edited), for the uniqueness and channel-wide claim checks.
    /// </summary>
    public static Expression<Func<NewsShow, bool>> OtherHoldsYouTubeChannel(Guid excludedId, string channelId) =>
        x => x.Id != excludedId &&
             ((x.Indexing != null && x.Indexing.YouTubeChannelId == channelId) ||
              (x.AdditionalYouTubeChannels != null &&
               x.AdditionalYouTubeChannels.Any(c => c.YouTubeChannelId == channelId)));

    /// <summary>
    /// The news show has indexing settings or additional YouTube channels, so it can own a discovered episode.
    /// </summary>
    public static Expression<Func<NewsShow, bool>> HasIndexingOrAdditionalYouTubeChannels() =>
        x => x.Indexing != null || x.AdditionalYouTubeChannels != null;
}
