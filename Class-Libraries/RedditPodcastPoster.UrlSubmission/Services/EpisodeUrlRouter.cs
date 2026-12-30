using Microsoft.Extensions.Logging;
using RedditPodcastPoster.Models.Catalogue;
using RedditPodcastPoster.Models.Podcasts;
using RedditPodcastPoster.PodcastServices.Abstractions.Models;
using RedditPodcastPoster.PodcastServices.Abstractions.Streaming;
using RedditPodcastPoster.PodcastServices.Apple;
using RedditPodcastPoster.PodcastServices.Spotify;
using RedditPodcastPoster.PodcastServices.YouTube;
using RedditPodcastPoster.UrlSubmission.Models;

namespace RedditPodcastPoster.UrlSubmission.Services;

/// <summary>Where an episode URL belongs: its owner ids, and the podcast or news organisation / TV show that gets it.</summary>
/// <param name="Owner">The owner lookup; null when it was not run.</param>
/// <param name="Podcast">The podcast that keeps the URL (may be removed: callers check).</param>
/// <param name="Parent">The news organisation / TV show that gets the URL instead of a podcast.</param>
public sealed record EpisodeUrlRoute(EpisodeUrlOwner? Owner, Podcast? Podcast, CatalogueParentMatch? Parent);

/// <summary>
/// The single channel-owner routing rule for a URL with no curator target, shared by the toolbar submit
/// (<see cref="Submitters.UrlSubmitter"/>) and discovery (<see cref="Submitters.DiscoveryUrlSubmitter"/>): a URL
/// whose channel / show a news organisation or TV show owns is never filed under (or as) a new podcast.
/// </summary>
public interface IEpisodeUrlRouter
{
    /// <summary>
    /// Owner lookup, then: the owning podcast keeps the URL, unless it is playlist-scoped on a channel a news
    /// organisation / TV show owns and the video is not in its playlist; with no owning podcast, the news
    /// organisation / TV show that owns the channel / show gets it. Non-platform URLs only get the podcast.
    /// Owner-lookup failures propagate (the caller cannot tell who owns the URL).
    /// </summary>
    Task<EpisodeUrlRoute> RouteByOwner(Uri url, IndexingContext indexingContext);

    /// <summary>
    /// A podcast matched only by YouTube channel, scoped to one playlist of that channel (e.g. a show on a news
    /// outlet's channel), keeps the URL only when the video is in its playlist. Otherwise the news organisation
    /// or TV show that owns the channel gets it. With no owning parent the podcast keeps it (unchanged).
    /// </summary>
    Task<(Podcast? Podcast, CatalogueParentMatch? Parent)> PreferParentOverPlaylistScopedPodcast(
        Podcast podcast,
        EpisodeUrlOwnerIds ids,
        Uri url,
        IndexingContext indexingContext);

    /// <summary>
    /// The news organisation / TV show that owns the URL's channel / show, resolving the owner ids when
    /// <paramref name="owner"/> is null. A lookup failure fails closed (<see cref="InvalidOperationException"/>):
    /// with the owner unknown, going on would create a podcast for a channel a parent may own. Ownership is
    /// channel-id only (main <c>indexing</c> or <c>additionalYouTubeChannels</c>); there is no title-unclaimed
    /// fallback (#1609: US namesake risk when desk data regresses).
    /// </summary>
    Task<CatalogueParentMatch?> FindOwningParent(Uri url, EpisodeUrlOwner? owner, IndexingContext indexingContext);
}

public class EpisodeUrlRouter(
    IPodcastService podcastService,
    ICatalogueParentLookup catalogueParentLookup,
    ILogger<EpisodeUrlRouter> logger) : IEpisodeUrlRouter
{
    /// <summary>Spotify, YouTube or Apple Podcasts: the URLs that can be routed to a news organisation or TV show.</summary>
    public static bool IsPodcastPlatformUrl(Uri url) =>
        SpotifyPodcastServiceMatcher.IsMatch(url) ||
        YouTubePodcastServiceMatcher.IsMatch(url) ||
        ApplePodcastServiceMatcher.IsMatch(url);

    /// <summary>
    /// Hub filing under a TV show or news organisation (TvShowEpisode / NewsReport): podcast platforms plus any
    /// URL the streaming catalog recognises (Channel 4, BBC iPlayer, Netflix, …), except link-only services (Kanopy),
    /// which have no scraper to create the item from. Film has no parent and does
    /// not use this predicate. Owner auto-routing still uses <see cref="IsPodcastPlatformUrl"/> only — channel/show
    /// ownership is podcast-platform shaped.
    /// </summary>
    public static bool CanFileUnderCatalogueParent(Uri url) =>
        IsPodcastPlatformUrl(url) ||
        (StreamingServiceCatalog.TryResolveKey(url) is { } key &&
         !(StreamingServiceWire.TryParse(key, out var service) && StreamingServiceWire.IsLinkOnly(service)));

    public async Task<EpisodeUrlRoute> RouteByOwner(Uri url, IndexingContext indexingContext)
    {
        var owner = await podcastService.GetEpisodeUrlOwner(url, indexingContext);
        var podcast = owner?.Podcast;
        if (owner == null || !IsPodcastPlatformUrl(url))
        {
            return new EpisodeUrlRoute(owner, podcast, null);
        }

        if (owner.ChannelRouteDecided)
        {
            // PodcastService already applied playlist membership and the parent rule for this channel.
            return new EpisodeUrlRoute(owner, podcast, owner.Parent);
        }

        if (podcast != null)
        {
            var (kept, parent) =
                await PreferParentOverPlaylistScopedPodcast(podcast, owner.Ids, url, indexingContext);
            return new EpisodeUrlRoute(owner, kept, parent);
        }

        return new EpisodeUrlRoute(owner, null, await FindOwningParent(url, owner, indexingContext));
    }

    public async Task<(Podcast? Podcast, CatalogueParentMatch? Parent)> PreferParentOverPlaylistScopedPodcast(
        Podcast podcast,
        EpisodeUrlOwnerIds ids,
        Uri url,
        IndexingContext indexingContext)
    {
        var channelId = ids.YouTubeChannelId;
        var playlistId = CatalogueParentYouTubeChannels.Of(podcast).PlaylistIdOn(channelId);
        // Playlist-scoped on this channel only (main or additional #1615); channel-wide podcasts keep the video.
        if (string.IsNullOrWhiteSpace(channelId) || string.IsNullOrWhiteSpace(playlistId))
        {
            return (podcast, null);
        }

        // Channel ownership only (main or additionalYouTubeChannels). No FindUnclaimedByYouTubeChannelTitle:
        // that filed AU A Current Affair clips under US Twentieth Television (#1609 rejected). Desk must hold
        // the channel id (e.g. 9 News Australia) or a NewsShow holding it (#1616).
        var channelOwner = await catalogueParentLookup.FindByOwner(ids, url, indexingContext);
        if (channelOwner == null)
        {
            return (podcast, null);
        }

        var inPlaylist = await podcastService.IsVideoInPodcastPlaylist(podcast, url, indexingContext, channelId);
        if (inPlaylist == true)
        {
            return (podcast, null);
        }

        if (inPlaylist == null)
        {
            throw new InvalidOperationException(
                $"Could not check whether '{url}' is in the playlist of podcast '{podcast.Name}', which shares its channel with {channelOwner.Kind} '{channelOwner.Parent.Name}'. Retry, or submit with the podcast or {channelOwner.Kind} name.");
        }

        logger.LogInformation(
            "Video '{Url}' is not in playlist '{PlaylistId}' of podcast '{PodcastName}' ({PodcastId}); routing to channel owner {Kind} '{ParentName}' ({ParentId}).",
            url, playlistId, podcast.Name, podcast.Id, channelOwner.Kind, channelOwner.Parent.Name,
            channelOwner.Parent.Id);
        return (null, channelOwner);
    }

    public async Task<CatalogueParentMatch?> FindOwningParent(
        Uri url,
        EpisodeUrlOwner? owner,
        IndexingContext indexingContext)
    {
        owner ??= await TryGetEpisodeUrlOwner(url, indexingContext);
        if (owner == null)
        {
            return null;
        }

        if (owner.ChannelRouteDecided)
        {
            return owner.Parent;
        }

        // Channel-id ownership only (main or additionalYouTubeChannels). No FindUnclaimedByYouTubeChannelTitle:
        // that filed AU A Current Affair clips under US Twentieth Television when desk indexing lagged (#1609).
        // Persist the channel id on the desk or on the NewsShow (#1616); title match is not safe for namesakes.
        return await catalogueParentLookup.FindByOwner(owner.Ids, url, indexingContext);
    }

    private async Task<EpisodeUrlOwner?> TryGetEpisodeUrlOwner(Uri url, IndexingContext indexingContext)
    {
        try
        {
            return await podcastService.GetEpisodeUrlOwner(url, indexingContext);
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or HttpRequestException)
        {
            logger.LogError(e,
                "Could not resolve the channel / show of '{Url}'; refusing to create a podcast it might not own.", url);
            throw new InvalidOperationException(
                $"Could not check which podcast, news organisation or TV show owns '{url}'. Retry, or submit with a podcast, news organisation or TV show.",
                e);
        }
    }
}
