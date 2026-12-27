using System.Linq.Expressions;
using RedditPodcastPoster.Models.Podcasts;

namespace RedditPodcastPoster.Persistence.Abstractions.Episodes;

/// <summary>
/// Cosmos LINQ predicates for podcasts' YouTube channels (#1615). A podcast holds a channel as its main
/// <c>youTubeChannelId</c> or as one of its own <c>additionalYouTubeChannels[]</c>, so every owner lookup, uniqueness
/// check and channel-wide claim check that finds a podcast by channel must use <see cref="HoldsYouTubeChannel"/> (or
/// <see cref="OtherHoldsYouTubeChannel"/>) and not match the main channel alone.
/// </summary>
public static class PodcastCosmosFilters
{
    /// <summary>
    /// The podcast holds <paramref name="channelId"/> as its main channel or as one of its additional channels
    /// (whole channel or playlist-scoped; callers that care about channel-wide claims check that in memory).
    /// </summary>
    public static Expression<Func<Podcast, bool>> HoldsYouTubeChannel(string channelId) =>
        x => x.YouTubeChannelId == channelId ||
             (x.AdditionalYouTubeChannels != null &&
              x.AdditionalYouTubeChannels.Any(c => c.YouTubeChannelId == channelId));

    /// <summary>
    /// <see cref="HoldsYouTubeChannel"/> for any podcast other than <paramref name="excludedId"/> (the podcast being
    /// edited), for the uniqueness and channel-wide claim checks.
    /// </summary>
    public static Expression<Func<Podcast, bool>> OtherHoldsYouTubeChannel(Guid excludedId, string channelId) =>
        x => x.Id != excludedId &&
             (x.YouTubeChannelId == channelId ||
              (x.AdditionalYouTubeChannels != null &&
               x.AdditionalYouTubeChannels.Any(c => c.YouTubeChannelId == channelId)));
}
