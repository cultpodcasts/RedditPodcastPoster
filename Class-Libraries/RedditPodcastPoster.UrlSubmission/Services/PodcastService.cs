using Microsoft.Extensions.Logging;
using RedditPodcastPoster.Models.Extensions;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using RedditPodcastPoster.PodcastServices.Abstractions;
using RedditPodcastPoster.PodcastServices.Apple;
using RedditPodcastPoster.PodcastServices.Apple.Resolvers;
using RedditPodcastPoster.PodcastServices.Spotify;
using RedditPodcastPoster.PodcastServices.Spotify.Models;
using RedditPodcastPoster.PodcastServices.Spotify.Resolvers;
using RedditPodcastPoster.PodcastServices.YouTube;
using RedditPodcastPoster.PodcastServices.YouTube.Clients;
using RedditPodcastPoster.PodcastServices.YouTube.Playlist;
using RedditPodcastPoster.PodcastServices.YouTube.Resolvers;
using RedditPodcastPoster.PodcastServices.YouTube.Video;
using RedditPodcastPoster.PodcastServices.Abstractions.Categorisers;
using RedditPodcastPoster.PodcastServices.Abstractions.Models;
using RedditPodcastPoster.UrlSubmission.Models;
using Podcast = RedditPodcastPoster.Models.Podcasts.Podcast;

namespace RedditPodcastPoster.UrlSubmission.Services;

public class PodcastService(
    IYouTubeServiceWrapper youTubeService,
    IPodcastRepository podcastRepository,
    ISpotifyEpisodeResolver spotifyEpisodeResolver,
    IYouTubeVideoService youTubeVideoService,
    INonPodcastServiceAdapterResolver nonPodcastServiceAdapterResolver,
    IYouTubePlaylistMembership youTubePlaylistMembership,
    ICatalogueParentLookup catalogueParentLookup,
    ILogger<PodcastService> logger
) : IPodcastService
{
    public async Task<Podcast?> GetPodcastFromEpisodeUrl(Uri url, IndexingContext indexingContext) =>
        (await GetEpisodeUrlOwner(url, indexingContext)).Podcast;

    public async Task<EpisodeUrlOwner> GetEpisodeUrlOwner(Uri url, IndexingContext indexingContext)
    {
        var ids = await GetOwnerIds(url, indexingContext);
        return string.IsNullOrWhiteSpace(ids.YouTubeChannelId)
            ? new EpisodeUrlOwner(await MatchPodcast(ids), ids)
            : await MatchYouTubeChannelOwner(ids, url, indexingContext);
    }

    public Task<bool?> IsVideoInPodcastPlaylist(Podcast podcast, Uri url, IndexingContext indexingContext) =>
        youTubePlaylistMembership.IsVideoInPlaylist(
            youTubeService, podcast.YouTubePlaylistId, url, indexingContext.SkipYouTubeUrlResolving);

    /// <summary>
    /// The single decision point for which podcast, news organisation or TV show owns a YouTube video, from the
    /// podcasts on its channel (the router does not re-check it):
    /// <list type="number">
    /// <item>No podcast on the channel: undecided, the router looks for an owning parent (existing behaviour).</item>
    /// <item>Removed podcasts never compete with live ones; a channel with only removed podcasts returns one, so the
    /// submit is refused as removed rather than re-creating the podcast.</item>
    /// <item>One live podcast and no resolvable parent on the channel: if it is playlist-scoped, a news organisation
    /// or TV show that matches the channel title but has no youtube-channel-id yet (unclaimed) is treated as the
    /// channel-wide parent so playlist misses go there (#1609); otherwise the lone podcast owns the video with no
    /// membership call. Ambiguous parents still keep that lone podcast (main-compatible; #1184).</item>
    /// <item>A podcast whose playlist contains the video wins (null and empty playlist ids are both channel-wide;
    /// malformed, deleted, or private/inaccessible playlists count as not containing it).</item>
    /// <item>Otherwise a news organisation or TV show that claims the channel (channel-wide, or its playlist contains
    /// the video) wins over a channel-wide podcast.</item>
    /// <item>A playlist-scoped parent whose playlist does not contain the video never takes it.</item>
    /// <item>Otherwise the channel-wide podcast (indexAll / title-regex / channel-title tie-breaks); else the only
    /// playlist podcast keeps it (legacy, even when a playlist-scoped parent shares the channel); else several
    /// playlist podcasts that all miss are ambiguous. When parents are ambiguous and there is exactly one
    /// channel-wide podcast, that podcast keeps the URL; with none, ambiguous parents fail closed (#1184).</item>
    /// <item>Membership that could not be checked (quota, outage) fails closed.</item>
    /// </list>
    /// </summary>
    private async Task<EpisodeUrlOwner> MatchYouTubeChannelOwner(
        EpisodeUrlOwnerIds ids, Uri url, IndexingContext indexingContext)
    {
        var channelId = ids.YouTubeChannelId!;
        var all = await podcastRepository.GetAllBy(podcast => podcast.YouTubeChannelId == channelId).ToArrayAsync();
        if (all.Length == 0)
        {
            return new EpisodeUrlOwner(null, ids);
        }

        EpisodeUrlOwner Podcast(Podcast podcast) => new(podcast, ids, null, true);

        var live = all.Where(x => !x.IsRemoved()).ToArray();
        if (live.Length == 0)
        {
            return Podcast(all.OrderBy(x => x.Id).First());
        }

        CatalogueParentMatch? parent = null;
        AmbiguousParentNameException? ambiguousParents = null;
        try
        {
            parent = await catalogueParentLookup.FindByOwner(ids, url, indexingContext);
        }
        catch (AmbiguousParentNameException ex)
        {
            // Decision (#1184): do not fail the URL before podcast membership. A lone podcast still keeps it
            // (main-compatible). With several podcasts, membership / the single channel-wide podcast may still
            // decide; only when nothing channel-wide remains do we rethrow.
            ambiguousParents = ex;
        }

        if (live.Length == 1 && parent == null)
        {
            if (ambiguousParents != null)
            {
                logger.LogWarning(ambiguousParents,
                    "Multiple parents claim youtube-channel-id '{ChannelId}' with no tie-break, but the only live podcast on it keeps '{Url}' (main-compatible).",
                    channelId, url);
                return Podcast(live[0]);
            }

            // That's ACA shape (#1609): one playlist-scoped podcast on the channel, and the news organisation that
            // should own programme clips has no indexing.youTubeChannelId yet. FindByOwner misses it; match by
            // channel title and fall through so a playlist miss goes to the organisation, not the show podcast.
            if (!string.IsNullOrWhiteSpace(live[0].YouTubePlaylistId) &&
                !string.IsNullOrWhiteSpace(ids.YouTubeChannelTitle))
            {
                try
                {
                    parent = await catalogueParentLookup.FindUnclaimedByYouTubeChannelTitle(
                        ids.YouTubeChannelTitle);
                }
                catch (AmbiguousParentNameException ex)
                {
                    logger.LogWarning(ex,
                        "Multiple unclaimed parents match youtube channel title '{Title}' with no tie-break; the only live podcast on '{ChannelId}' keeps '{Url}' (main-compatible).",
                        ids.YouTubeChannelTitle, channelId, url);
                    return Podcast(live[0]);
                }

                if (parent == null)
                {
                    return Podcast(live[0]);
                }

                logger.LogWarning(
                    "'{Url}' matched unclaimed {Kind} '{ParentName}' ({ParentId}) by channel title '{Title}' on youtube-channel-id '{ChannelId}'; indexing.youTubeChannelId is unset. Persist via admin API — the website field is read-only.",
                    url, parent.Kind, parent.Parent.Name, parent.Parent.Id, ids.YouTubeChannelTitle, channelId);
            }
            else
            {
                return Podcast(live[0]);
            }
        }

        var playlistPodcasts = live.Where(x => !string.IsNullOrWhiteSpace(x.YouTubePlaylistId)).ToArray();
        var channelWide = live.Where(x => string.IsNullOrWhiteSpace(x.YouTubePlaylistId)).ToArray();

        var containing = new List<Podcast>();
        var unknown = new List<Podcast>();
        foreach (var candidate in playlistPodcasts)
        {
            var inPlaylist = await youTubePlaylistMembership.IsVideoInPlaylist(
                youTubeService, candidate.YouTubePlaylistId, url, indexingContext.SkipYouTubeUrlResolving);
            if (inPlaylist == true)
            {
                containing.Add(candidate);
            }
            else if (inPlaylist == null)
            {
                unknown.Add(candidate);
            }
        }

        if (containing.Count == 1)
        {
            return Podcast(containing[0]);
        }

        if (containing.Count > 1)
        {
            return Podcast(BreakChannelTie(containing, ids, channelId));
        }

        if (unknown.Count > 0)
        {
            throw FailClosed(
                $"Could not check whether '{url}' is in the playlist of podcast(s) " +
                $"{string.Join(", ", unknown.Select(x => $"'{x.Id}'"))} on youtube-channel-id '{channelId}'. Retry, or submit with a podcast name.");
        }

        // The parent's playlist on *this* channel: an additional channel of a news organisation is not scoped by
        // the main channel's playlist (#1370).
        var parentClaims = parent == null
            ? false
            : await youTubePlaylistMembership.IsVideoInPlaylist(
                youTubeService, parent.YouTubeChannels.PlaylistIdOn(channelId), url,
                indexingContext.SkipYouTubeUrlResolving);
        if (parentClaims == null)
        {
            throw FailClosed(
                $"Could not check whether '{url}' is in the playlist of {parent!.Kind} '{parent.Parent.Id}' on youtube-channel-id '{channelId}'. Retry, or submit with a podcast, news organisation or TV show name.");
        }

        if (parentClaims == true)
        {
            if (channelWide.Length > 0)
            {
                logger.LogWarning(
                    "{Kind} '{ParentId}' claims youtube-channel-id '{ChannelId}', so '{Url}' goes to it rather than channel-wide podcast(s) {PodcastIds}. Give those podcasts a youtube-playlist-id.",
                    parent!.Kind, parent.Parent.Id, channelId, url, string.Join(", ", channelWide.Select(x => x.Id)));
            }

            return new EpisodeUrlOwner(null, ids, parent, true);
        }

        if (channelWide.Length > 0)
        {
            if (ambiguousParents != null && channelWide.Length == 1)
            {
                logger.LogWarning(ambiguousParents,
                    "Multiple parents claim youtube-channel-id '{ChannelId}' with no tie-break; keeping the single channel-wide podcast for '{Url}' (main-compatible).",
                    channelId, url);
            }

            return Podcast(BreakChannelTie(channelWide, ids, channelId));
        }

        if (ambiguousParents != null)
        {
            throw ambiguousParents;
        }

        if (playlistPodcasts.Length == 1)
        {
            logger.LogInformation(
                "'{Url}' is not in the playlist of podcast '{PodcastId}', the only live podcast on youtube-channel-id '{ChannelId}'; keeping it as the owner.",
                url, playlistPodcasts[0].Id, channelId);
            return Podcast(playlistPodcasts[0]);
        }

        throw FailClosed(
            $"'{url}' is not in the playlist of any of the {playlistPodcasts.Length} podcasts on youtube-channel-id '{channelId}'. Submit it with a podcast name.");
    }

    private InvalidOperationException FailClosed(string message)
    {
        var exception = new InvalidOperationException(message);
        logger.LogError(exception, message);
        return exception;
    }

    private Podcast BreakChannelTie(IReadOnlyList<Podcast> candidates, EpisodeUrlOwnerIds ids, string channelId)
    {
        IEnumerable<Podcast> matches = candidates;
        if (matches.Count() > 1 && matches.Count(x =>
                x.IndexAllEpisodes || !string.IsNullOrWhiteSpace(x.EpisodeIncludeTitleRegex)) == 1)
        {
            matches = matches.Where(x => x.IndexAllEpisodes || !string.IsNullOrWhiteSpace(x.EpisodeIncludeTitleRegex));
        }

        if (matches.Count() > 1)
        {
            var videoChannelName = (ids.YouTubeChannelTitle ?? string.Empty).Trim().ToLowerInvariant();
            matches = matches.Where(x => x.Name.Trim().ToLowerInvariant() == videoChannelName);
            if (matches.Count() != 1)
            {
                var message = $"Multiple podcasts with youtube-channel-id '{channelId}'.";
                var invalidOperationException = new InvalidOperationException(message);
                logger.LogError(invalidOperationException, message);
                throw invalidOperationException;
            }
        }

        return matches.Single();
    }

    public async Task<EpisodeUrlOwnerIds> GetOwnerIds(Uri url, IndexingContext indexingContext)
    {
        if (SpotifyPodcastServiceMatcher.IsMatch(url))
        {
            var episodeId = SpotifyIdResolver.GetEpisodeId(url);
            if (string.IsNullOrWhiteSpace(episodeId))
            {
                throw new ArgumentException($"Unable to extract spotify-episode-id from '{url}'.", nameof(url));
            }

            var findSpotifyEpisodeRequest = new FindSpotifyEpisodeRequest(string.Empty, string.Empty,
                episodeId, string.Empty, null, false, Market: Market.CountryCode);
            var episode = await spotifyEpisodeResolver.FindEpisode(findSpotifyEpisodeRequest, indexingContext);
            if (episode.FullEpisode == null)
            {
                throw new InvalidOperationException(
                    $"Unable to find spotify-full-show for spotify-episode with spotify-episode-id '{episodeId}'.");
            }

            return new EpisodeUrlOwnerIds(SpotifyShowId: episode.FullEpisode.Show.Id);
        }

        if (YouTubePodcastServiceMatcher.IsMatch(url))
        {
            var videoId = YouTubeIdResolver.Extract(url);
            if (string.IsNullOrWhiteSpace(videoId))
            {
                throw new ArgumentException($"Unable to extract youtube-video-id from '{url}'.", nameof(url));
            }

            var episodes =
                await youTubeVideoService.GetVideoContentDetails(youTubeService, [videoId], indexingContext, true);
            if (episodes == null || !episodes.Any())
            {
                throw new InvalidOperationException($"Unable to find youtube-video for youtube-video-id '{videoId}'.");
            }

            var snippet = episodes.First().Snippet;
            return new EpisodeUrlOwnerIds(YouTubeChannelId: snippet.ChannelId, YouTubeChannelTitle: snippet.ChannelTitle);
        }

        if (ApplePodcastServiceMatcher.IsMatch(url))
        {
            var podcastId = AppleIdResolver.GetPodcastId(url);
            if (podcastId == null)
            {
                throw new ArgumentException($"Unable to extract apple-episode-id from '{url}'.", nameof(url));
            }

            return new EpisodeUrlOwnerIds(ApplePodcastId: podcastId);
        }

        if (nonPodcastServiceAdapterResolver.ForSubmit(url) != null)
        {
            return EpisodeUrlOwnerIds.None;
        }

        throw new ArgumentException($"Unable to determine service for url '{url}'.", nameof(url));
    }

    private async Task<Podcast?> MatchPodcast(EpisodeUrlOwnerIds ids)
    {
        IEnumerable<Podcast> v2Podcasts;
        if (ids.SpotifyShowId is { } spotifyShowId)
        {
            v2Podcasts = await podcastRepository.GetAllBy(podcast => podcast.SpotifyId == spotifyShowId)
                .ToArrayAsync();
        }
        else if (ids.ApplePodcastId is { } podcastId)
        {
            v2Podcasts = await podcastRepository.GetAllBy(podcast => podcast.AppleId == podcastId).ToArrayAsync();
        }
        else
        {
            v2Podcasts = [];
        }

        if (v2Podcasts.Count() > 1 && v2Podcasts.Any(x => !x.IsRemoved()))
        {
            // A removed podcast never competes with a live one for the same show.
            v2Podcasts = v2Podcasts.Where(x => !x.IsRemoved());
        }

        if (v2Podcasts.Count() > 1)
        {
            v2Podcasts = v2Podcasts.Where(x => x.IndexAllEpisodes);
        }

        var v2Podcast = v2Podcasts.SingleOrDefault();
        return v2Podcast;
    }
}
