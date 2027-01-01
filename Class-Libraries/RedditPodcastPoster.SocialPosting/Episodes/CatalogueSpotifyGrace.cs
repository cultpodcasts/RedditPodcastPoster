using RedditPodcastPoster.Models.Episodes;
using RedditPodcastPoster.Models.Podcasts;
using RedditPodcastPoster.Models.Serialization;

namespace RedditPodcastPoster.SocialPosting.Episodes;

/// <summary>
/// Catalogue playables only (#1929, narrows #1674 / #1809): a post that would carry an Apple URL (the preferred URL
/// order is YouTube, Spotify, Apple, then other services, so only an item with neither YouTube nor Spotify) is made
/// only when the item has <see cref="Episode.Created"/>.
/// <list type="bullet">
/// <item>No <c>Created</c> (every row created before the stamp existed): never posted on an Apple URL.</item>
/// <item><c>Created</c>, the parent has a Spotify show and the item has no Spotify URL: held for
/// <see cref="Window"/> from <c>Created</c> (Spotify renders a player in the post; Apple does not), then posted.</item>
/// <item><c>Created</c>, the parent has no Spotify show: posted at once.</item>
/// <item>Already posted on either platform: never held (the post must not restart a hold).</item>
/// </list>
/// </summary>
public static class CatalogueSpotifyGrace
{
    /// <summary>How long after Created an Apple-URL post waits for a Spotify URL.</summary>
    public static readonly TimeSpan Window = TimeSpan.FromHours(6);

    /// <summary>Stable log prefix for a held item (App Insights keys off it).</summary>
    public const string HeldLogPrefix = "CatalogueAppleUrlHeldForSpotify";

    /// <summary>Stable log prefix for an Apple-only item refused because it has no <c>Created</c>.</summary>
    public const string NoCreatedLogPrefix = "CatalogueAppleUrlNoCreated";

    public enum AppleUrlDecision
    {
        /// <summary>The post would not use an Apple URL: this rule does not apply.</summary>
        NotAnApplePost,

        /// <summary>The post would use an Apple URL and the item has no <c>Created</c>: never postable.</summary>
        NoCreated,

        /// <summary>Held until <c>Created</c> + <see cref="Window"/> for a Spotify URL.</summary>
        HeldForSpotify,

        /// <summary>Postable on its Apple URL.</summary>
        Postable
    }

    public static AppleUrlDecision Evaluate(PodcastBase parent, Episode episode, DateTime nowUtc)
    {
        if (!EpisodeServicePresence.TryGetPreferredSocialPost(episode, out _, out var serviceKey, out _) ||
            serviceKey != ServiceKeys.Apple)
        {
            return AppleUrlDecision.NotAnApplePost;
        }

        if (episode.Created is not { } created)
        {
            return AppleUrlDecision.NoCreated;
        }

        if (string.IsNullOrWhiteSpace(parent.SpotifyId) || episode.Tweeted || episode.BlueskyPosted)
        {
            return AppleUrlDecision.Postable;
        }

        return UtcDateTimes.ToUtc(nowUtc) < UtcDateTimes.ToUtc(created) + Window
            ? AppleUrlDecision.HeldForSpotify
            : AppleUrlDecision.Postable;
    }
}
