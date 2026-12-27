using RedditPodcastPoster.Models.News;
using RedditPodcastPoster.Models.Podcasts;
using RedditPodcastPoster.Models.TvShows;

namespace RedditPodcastPoster.Models.Catalogue;

/// <summary>
/// The YouTube channels a news organisation, news show, TV show, or podcast holds, and the playlist (if any) that scopes it on
/// each: the main channel id with its playlist, and, for a news organisation (#1370), news show (#1616) or podcast (#1615), each of
/// <c>additionalYouTubeChannels</c> with its own optional playlist. TV shows hold the main channel only. Shared owner
/// lookup, discovery matching and the channel-wide claim checks read a parent's channels through this. Built from
/// <see cref="Of(NewsOrganisation)"/>, <see cref="Of(TvShow)"/>, or <see cref="Of(Podcast)"/>; a snapshot of the parent
/// when it was built.
/// </summary>
public sealed class CatalogueParentYouTubeChannels
{
    private readonly string? _mainChannelId;
    private readonly string? _mainPlaylistId;
    private readonly IReadOnlyList<AdditionalYouTubeChannel> _additional;

    private CatalogueParentYouTubeChannels(
        string? mainChannelId,
        string? mainPlaylistId,
        IReadOnlyList<AdditionalYouTubeChannel> additional)
    {
        _mainChannelId = string.IsNullOrWhiteSpace(mainChannelId) ? null : mainChannelId.Trim();
        _mainPlaylistId = string.IsNullOrWhiteSpace(mainPlaylistId) ? null : mainPlaylistId.Trim();
        _additional = additional;
    }

    private CatalogueParentYouTubeChannels(
        CatalogueIndexingSource? indexing,
        IReadOnlyList<AdditionalYouTubeChannel> additional)
        : this(indexing?.YouTubeChannelId, indexing?.YouTubePlaylistId, additional)
    {
    }

    /// <summary>A TV show holds its main channel only.</summary>
    public static CatalogueParentYouTubeChannels Of(TvShow show)
    {
        ArgumentNullException.ThrowIfNull(show);
        return new CatalogueParentYouTubeChannels(show.Indexing, []);
    }

    /// <summary>A news organisation holds its main channel and its additional channels.</summary>
    public static CatalogueParentYouTubeChannels Of(NewsOrganisation organisation)
    {
        ArgumentNullException.ThrowIfNull(organisation);
        return new CatalogueParentYouTubeChannels(
            organisation.Indexing, organisation.AdditionalYouTubeChannels ?? []);
    }

    /// <summary>A news show holds its main channel and its additional channels (#1616).</summary>
    public static CatalogueParentYouTubeChannels Of(NewsShow show)
    {
        ArgumentNullException.ThrowIfNull(show);
        return new CatalogueParentYouTubeChannels(
            show.Indexing, show.AdditionalYouTubeChannels ?? []);
    }

    /// <summary>A podcast holds its main <see cref="Podcast.YouTubeChannelId"/> and its additional channels (#1615).</summary>
    public static CatalogueParentYouTubeChannels Of(Podcast podcast)
    {
        ArgumentNullException.ThrowIfNull(podcast);
        return new CatalogueParentYouTubeChannels(
            podcast.YouTubeChannelId,
            podcast.YouTubePlaylistId,
            podcast.AdditionalYouTubeChannels ?? []);
    }

    /// <summary>The main channel (when set) followed by each additional channel, without repeats.</summary>
    public IReadOnlyList<string> All()
    {
        var all = new List<string>();
        if (_mainChannelId is { } main)
        {
            all.Add(main);
        }

        foreach (var additional in _additional)
        {
            if (!all.Contains(additional.YouTubeChannelId, StringComparer.Ordinal))
            {
                all.Add(additional.YouTubeChannelId);
            }
        }

        return all;
    }

    /// <summary>True when <paramref name="channelId"/> is the main or an additional YouTube channel of this parent.</summary>
    public bool Holds(string? channelId) =>
        !string.IsNullOrWhiteSpace(channelId) && All().Contains(channelId.Trim(), StringComparer.Ordinal);

    /// <summary>
    /// True when <paramref name="channelId"/> is one of this parent's additional channels and not also the main
    /// channel. A curator attached a brand channel to a desk (e.g. Nine's A Current Affair channel on 9 News Australia);
    /// #1568 must not steal that claim to a foreign namesake matched only by channel title. Same for a podcast's
    /// additional channels (#1615).
    /// </summary>
    public bool HoldsAsAdditional(string? channelId)
    {
        if (string.IsNullOrWhiteSpace(channelId))
        {
            return false;
        }

        var trimmed = channelId.Trim();
        if (string.Equals(_mainChannelId, trimmed, StringComparison.Ordinal))
        {
            return false;
        }

        return _additional.Any(x => string.Equals(x.YouTubeChannelId, trimmed, StringComparison.Ordinal));
    }

    /// <summary>
    /// The playlist that scopes this parent on <paramref name="channelId"/>: that additional channel's own optional
    /// playlist when it is an additional channel, the main playlist for the main channel, and null (whole channel, or a
    /// channel the parent does not hold) otherwise. The main channel's playlist never scopes an additional channel.
    /// </summary>
    public string? PlaylistIdOn(string? channelId)
    {
        if (string.IsNullOrWhiteSpace(channelId))
        {
            return null;
        }

        var trimmed = channelId.Trim();
        var additional = _additional.FirstOrDefault(x =>
            string.Equals(x.YouTubeChannelId, trimmed, StringComparison.Ordinal));
        if (additional != null)
        {
            return additional.YouTubePlaylistId;
        }

        return string.Equals(_mainChannelId, trimmed, StringComparison.Ordinal) ? _mainPlaylistId : null;
    }

    /// <summary>True when this parent claims the whole of <paramref name="channelId"/> (held, and no playlist scopes it there).</summary>
    public bool ClaimsChannelWide(string? channelId) =>
        Holds(channelId) && string.IsNullOrWhiteSpace(PlaylistIdOn(channelId));
}
