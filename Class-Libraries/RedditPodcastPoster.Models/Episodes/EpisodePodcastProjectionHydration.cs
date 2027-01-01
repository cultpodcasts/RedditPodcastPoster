using RedditPodcastPoster.Models.Podcasts;

namespace RedditPodcastPoster.Models.Episodes;

/// <summary>
/// Whether an episode's denormalised podcast projection needs a Cosmos hydrate via
/// <see cref="Episode.SetPodcastProperties"/> (#1477). Covers D1 re-send fields (<c>podcastName</c>,
/// <c>publisherSearchTerms</c>, and since #1706 <c>publisherSpotifyId</c> and <c>publisherYouTubeChannelId</c>)
/// plus <c>parentRemoved</c>, which a 20 Nov 2026 dry run also found lagging and which search eligibility reads from
/// the episode.
/// </summary>
public static class EpisodePodcastProjectionHydration
{
    public static bool NeedsHydration(PodcastBase podcast, Episode episode)
    {
        ArgumentNullException.ThrowIfNull(podcast);
        ArgumentNullException.ThrowIfNull(episode);
        return Describe(podcast, episode).Any;
    }

    public static EpisodePodcastProjectionMismatch Describe(PodcastBase podcast, Episode episode)
    {
        ArgumentNullException.ThrowIfNull(podcast);
        ArgumentNullException.ThrowIfNull(episode);
        var nameLag = !string.Equals(episode.PodcastName?.Trim(), podcast.Name.Trim(), StringComparison.Ordinal);
        var termsLag = !string.Equals(NullIfBlank(episode.PublisherSearchTerms), NullIfBlank(podcast.SearchTerms),
            StringComparison.Ordinal);
        var removedLag = episode.ParentRemoved != podcast.Removed;
        var spotifyLag = !string.Equals(NullIfBlank(episode.PublisherSpotifyId), NullIfBlank(podcast.SpotifyId),
            StringComparison.Ordinal);
        var youTubeChannelLag = !string.Equals(NullIfBlank(episode.PublisherYouTubeChannelId),
            NullIfBlank(podcast.YouTubeChannelId), StringComparison.Ordinal);
        return new EpisodePodcastProjectionMismatch(nameLag, termsLag, removedLag, spotifyLag, youTubeChannelLag);
    }

    /// <summary>
    /// The one rule for an optional denormalised text value: blank is null, otherwise trimmed. Shared by
    /// <see cref="Episode.SetPodcastProperties"/>, this comparison and the D1 document builder, so the three cannot
    /// drift (a drift would show as a perpetual "behind" or a missed re-send).
    /// </summary>
    public static string? NullIfBlank(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}

/// <param name="PodcastName">Episode <c>podcastName</c> differs from the live podcast name (trimmed).</param>
/// <param name="PublisherSearchTerms">Episode <c>publisherSearchTerms</c> differs from the live podcast search terms.</param>
/// <param name="ParentRemoved">Episode <c>parentRemoved</c> differs from the live podcast <c>removed</c>.</param>
/// <param name="PublisherSpotifyId">Episode <c>publisherSpotifyId</c> differs from the live podcast Spotify id (#1706).</param>
/// <param name="PublisherYouTubeChannelId">Episode <c>publisherYouTubeChannelId</c> differs from the live podcast channel id (#1706).</param>
public readonly record struct EpisodePodcastProjectionMismatch(
    bool PodcastName,
    bool PublisherSearchTerms,
    bool ParentRemoved,
    bool PublisherSpotifyId,
    bool PublisherYouTubeChannelId)
{
    public bool Any =>
        PodcastName || PublisherSearchTerms || ParentRemoved || PublisherSpotifyId || PublisherYouTubeChannelId;
}
