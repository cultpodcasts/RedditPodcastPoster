using RedditPodcastPoster.Models.Episodes;
using RedditPodcastPoster.Models.Podcasts;
using RedditPodcastPoster.Models.Serialization;

namespace RedditPodcastPoster.SocialPosting.Episodes;

/// <summary>
/// Catalogue playables only (#1929): a post that would carry an Apple URL waits for Spotify, because Spotify renders
/// a player in the post and Apple does not. The wait only applies when the parent has a Spotify show (otherwise
/// Spotify can never arrive) and the item has neither a YouTube nor a Spotify URL (the preferred post URL order is
/// YouTube, Spotify, Apple), and it is bounded so an item is never held forever.
/// <para>
/// "First indexed" is the stored document's Cosmos <c>_ts</c> (<see cref="Episode.Timestamp"/>); no created/indexed
/// member exists on catalogue playables and none is added. <c>_ts</c> is last-write time, so it equals first-indexed
/// until the document is rewritten; <see cref="MaxHoldAfterRelease"/> bounds a rewrite that moves it. A zero
/// <c>_ts</c> (unstamped, or a projection that never carried one) is never held.
/// </para>
/// </summary>
public static class CatalogueSpotifyGrace
{
    /// <summary>How long after first indexing an Apple-URL post waits for a Spotify URL.</summary>
    public static readonly TimeSpan Window = TimeSpan.FromHours(6);

    /// <summary>Hard bound from release: after this a document rewrite can no longer extend the hold.</summary>
    public static readonly TimeSpan MaxHoldAfterRelease = TimeSpan.FromHours(24);

    /// <summary>Stable log prefix for a held item (App Insights keys off it).</summary>
    private const long MaxUnixSeconds = 253402300799;

    public const string HeldLogPrefix = "CatalogueAppleUrlHeldForSpotify";

    public static bool ShouldHold(Podcast parent, Episode episode, DateTime nowUtc, out DateTime indexedUtc)
    {
        indexedUtc = default;
        // Already posted on another platform: marking it posted rewrote the document and moved _ts, so the post
        // itself must not restart the window. An out-of-range _ts is treated like zero (never held, never throws).
        if (string.IsNullOrWhiteSpace(parent.SpotifyId) || episode.Tweeted || episode.BlueskyPosted ||
            episode.Timestamp <= 0 || episode.Timestamp > MaxUnixSeconds)
        {
            return false;
        }

        if (!EpisodeServicePresence.TryGetPreferredSocialPost(episode, out _, out var serviceKey, out _) ||
            serviceKey != ServiceKeys.Apple)
        {
            return false;
        }

        indexedUtc = DateTimeOffset.FromUnixTimeSeconds(episode.Timestamp).UtcDateTime;
        var now = UtcDateTimes.ToUtc(nowUtc);
        return now < indexedUtc + Window &&
               now < UtcDateTimes.ToUtc(episode.ReleaseUtc) + MaxHoldAfterRelease;
    }
}
