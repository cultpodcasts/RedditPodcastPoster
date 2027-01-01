using RedditPodcastPoster.Models.Podcasts;
using Microsoft.Extensions.Logging;
using RedditPodcastPoster.Discovery.Models;
using RedditPodcastPoster.Models.Catalogue;
using RedditPodcastPoster.Models.News;
using RedditPodcastPoster.Persistence.Abstractions.Episodes;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using RedditPodcastPoster.PodcastServices.Abstractions;
using RedditPodcastPoster.PodcastServices.Abstractions.Models;
using RedditPodcastPoster.PodcastServices.YouTube.Clients;
using RedditPodcastPoster.PodcastServices.YouTube.Playlist;
using RedditPodcastPoster.PodcastServices.YouTube.Resolvers;
using Podcast = RedditPodcastPoster.Models.Podcasts.Podcast;

namespace RedditPodcastPoster.Discovery.Enrichers;

/// <summary>
/// Marks each discovered episode with the catalogue owners of its Spotify show, Apple podcast and YouTube channel: the
/// podcast, and the news organisation / TV show whose <c>indexing</c> holds the id (a migrated podcast keeps its id,
/// so <c>matchingPodcastIds</c> carries the parent's id as it carried the podcast's). An owner that indexes all
/// episodes eliminates the result downstream, because the indexer already picks those episodes up.
/// <para>
/// When several owners share a YouTube channel, a channel-wide owner (no playlist) is preferred over a playlist-scoped
/// one, the same tie-break as <c>CatalogueParentLookup.FindByOwner</c>. A playlist-scoped owner eliminates only a
/// video that is in its playlist; any other video on the channel stays matched and is not index-all.
/// </para>
/// <para>
/// A news organisation owns each of its <see cref="NewsOrganisation.AdditionalYouTubeChannels"/> as it owns its main
/// channel (#1370), and a podcast owns each of its <see cref="Podcast.AdditionalYouTubeChannels"/> the same way
/// (#1615): a video on one of them is matched to that owner, and that channel's own optional playlist (never the main
/// channel's) scopes it there and is the playlist reported for the result. Owners' channels are read through
/// <see cref="CatalogueParentYouTubeChannels"/>, so a TV show is only ever matched on its main channel.
/// </para>
/// </summary>
public class EpisodeResultsEnricher(
    IEpisodeResultEnricher episodeResultEnricher,
    IPodcastRepository podcastRepository,
    INewsOrganisationRepository newsOrganisationRepository,
    ITvShowRepository tvShowRepository,
    INewsShowRepository newsShowRepository,
    IYouTubePlaylistMembership youTubePlaylistMembership,
    IYouTubeServiceWrapper youTubeService,
    ILogger<EpisodeResultsEnricher> logger
) : IEpisodeResultsEnricher
{
    public async IAsyncEnumerable<EnrichedEpisodeResult> EnrichWithPodcastDetails(
        IEnumerable<EpisodeResult> episodeResults)
    {
        // News organisations / TV shows are few: load the indexed ones once per run and match in memory.
        IReadOnlyList<CatalogueOwner>? catalogueOwners = null;
        foreach (var episodeResult in episodeResults)
        {
            var podcasts = new List<Podcast>();
            var parents = new List<CatalogueOwner>();
            // YouTube-selected owners only. A Spotify / Apple match that also has a playlist must keep its index-all.
            var youTubePlaylistByOwner = new Dictionary<Guid, string?>();
            if (episodeResult.PodcastIds.Spotify is { } spotifyId && !string.IsNullOrWhiteSpace(spotifyId))
            {
                AddMatches(podcasts, await podcastRepository.GetAllBy(x => x.SpotifyId == spotifyId).ToArrayAsync());
                catalogueOwners ??= await LoadCatalogueOwners();
                Add(parents, FindParent(catalogueOwners, x => x.SpotifyId == spotifyId));
            }

            if (episodeResult.PodcastIds.Apple is { } appleId)
            {
                AddMatches(podcasts, await podcastRepository.GetAllBy(x => x.AppleId == appleId).ToArrayAsync());
                catalogueOwners ??= await LoadCatalogueOwners();
                Add(parents, FindParent(catalogueOwners, x => x.AppleId == appleId));
            }

            if (episodeResult.PodcastIds.YouTube is { } channelId && !string.IsNullOrWhiteSpace(channelId))
            {
                // Main or additionalYouTubeChannels (#1615), same as news HoldsYouTubeChannel.
                var channelPodcasts = await podcastRepository
                    .GetAllBy(PodcastCosmosFilters.HoldsYouTubeChannel(channelId))
                    .ToArrayAsync();
                var indexed = GetCurrentIndexed(PreferChannelWide(
                    channelPodcasts, x => CatalogueParentYouTubeChannels.Of(x).PlaylistIdOn(channelId)));
                if (Add(podcasts, indexed))
                {
                    youTubePlaylistByOwner[indexed!.Id] =
                        CatalogueParentYouTubeChannels.Of(indexed).PlaylistIdOn(channelId);
                }

                var removedOutlet = channelPodcasts.Any(x =>
                    x.IsRemoved() && CatalogueParentYouTubeChannels.Of(x).ClaimsChannelWide(channelId));
                foreach (var match in channelPodcasts)
                {
                    var playlistId = CatalogueParentYouTubeChannels.Of(match).PlaylistIdOn(channelId);
                    var livePlaylistShow = removedOutlet &&
                                           !match.IsRemoved() &&
                                           !string.IsNullOrEmpty(playlistId);
                    if (livePlaylistShow && !await VideoIsInPlaylist(playlistId!, episodeResult))
                    {
                        continue;
                    }

                    if (match.IsRemoved() || livePlaylistShow)
                    {
                        if (Add(podcasts, match))
                        {
                            youTubePlaylistByOwner[match.Id] = playlistId;
                        }
                    }
                }

                catalogueOwners ??= await LoadCatalogueOwners();
                var parent = FindYouTubeParent(catalogueOwners, channelId);
                if (Add(parents, parent))
                {
                    youTubePlaylistByOwner[parent!.Id] = parent.YouTubeChannels.PlaylistIdOn(channelId);
                }
            }

            var enriched = episodeResultEnricher.Enrich(episodeResult, podcasts.ToArray());
            // Prefer the playlist for the matched YouTube channel (main or additional #1615), not the main playlist alone.
            var podcastResults = enriched.PodcastResults.Select(result =>
                youTubePlaylistByOwner.TryGetValue(result.PodcastId, out var channelPlaylist)
                    ? new PodcastResult(
                        result.PodcastId,
                        result.IndexAllEpisodes,
                        result.Removed,
                        channelPlaylist ?? string.Empty,
                        result.SuppressesUnrelatedShows,
                        result.DescriptionRegex,
                        result.PodcastName)
                    : result).ToArray();
            var combined = parents.Count == 0
                ? podcastResults
                : podcastResults
                    .Concat(parents
                        .Where(parent => podcastResults.All(x => x.PodcastId != parent.Id))
                        .Select(parent => new PodcastResult(
                            parent.Id,
                            parent.IndexAllEpisodes,
                            parent.Removed,
                            (youTubePlaylistByOwner.TryGetValue(parent.Id, out var youTubePlaylistId)
                                ? youTubePlaylistId
                                : ReportedYouTubePlaylistId(parent, episodeResult)) ?? string.Empty,
                            suppressesUnrelatedShows: parent.Removed)))
                    .ToArray();
            yield return new EnrichedEpisodeResult(
                enriched.EpisodeResult,
                await ApplyPlaylistScope(episodeResult, combined, youTubePlaylistByOwner));
        }
    }

    /// <summary>
    /// The playlist reported for a parent that has no YouTube-selected entry (it was matched by Spotify / Apple
    /// first): its playlist on the result's YouTube channel when it holds that channel, so a video on an additional
    /// channel is not stamped with the main channel's playlist (#1370). Not used for playlist scoping.
    /// </summary>
    private static string? ReportedYouTubePlaylistId(CatalogueOwner parent, EpisodeResult episodeResult) =>
        episodeResult.PodcastIds.YouTube is { } channelId && parent.YouTubeChannels.Holds(channelId)
            ? parent.YouTubeChannels.PlaylistIdOn(channelId)
            : parent.Indexing.YouTubePlaylistId;

    /// <summary>
    /// Keeps the indexed owner the elimination rule already used, and every removed match, so a banned show
    /// stays visible beside an indexed row of that same show. A live playlist-scoped row is kept here for a
    /// Spotify or Apple id, which already names that show. A YouTube channel match attaches a live playlist
    /// show only when the video is in its playlist.
    /// </summary>
    private void AddMatches(List<Podcast> podcasts, Podcast[] matches)
    {
        Add(podcasts, GetCurrentIndexed(matches));
        foreach (var match in matches)
        {
            if (match.IsRemoved() || !string.IsNullOrEmpty(match.YouTubePlaylistId))
            {
                Add(podcasts, match);
            }
        }
    }

    /// <summary>
    /// Channel-wide owners (no playlist) win when several share a channel, as
    /// <c>CatalogueParentLookup.FindByOwner</c> does. Playlist-scoped owners stay only when every match is playlist-scoped.
    /// </summary>
    private static T[] PreferChannelWide<T>(T[] matches, Func<T, string?> playlistId)
    {
        if (matches.Length <= 1)
        {
            return matches;
        }

        var channelWide = matches.Where(x => string.IsNullOrWhiteSpace(playlistId(x))).ToArray();
        return channelWide.Length > 0 ? channelWide : matches;
    }

    private async Task<PodcastResult[]> ApplyPlaylistScope(
        EpisodeResult episode,
        PodcastResult[] results,
        Dictionary<Guid, string?> youTubePlaylistByOwner)
    {
        if (youTubePlaylistByOwner.Count == 0 || results.All(x => !x.IndexAllEpisodes))
        {
            return results;
        }

        var reported = new PodcastResult[results.Length];
        for (var i = 0; i < results.Length; i++)
        {
            var result = results[i];
            if (result.IndexAllEpisodes &&
                youTubePlaylistByOwner.TryGetValue(result.PodcastId, out var playlistId) &&
                !string.IsNullOrWhiteSpace(playlistId) &&
                !await VideoIsInPlaylist(playlistId, episode))
            {
                logger.LogInformation(
                    "Matched playlist-scoped owner '{OwnerId}' but the video is not in playlist '{PlaylistId}', so it is not index-all.",
                    result.PodcastId, playlistId);
                reported[i] = new PodcastResult(
                    result.PodcastId,
                    false,
                    result.Removed,
                    result.YouTubePlaylistId,
                    result.SuppressesUnrelatedShows,
                    result.DescriptionRegex,
                    result.PodcastName);
            }
            else
            {
                reported[i] = result;
            }
        }

        return reported;
    }

    /// <summary>
    /// A <c>list=</c> URL of this playlist needs no API call. Otherwise one playlist-items lookup. Unknown is not
    /// membership: the video stays discoverable.
    /// </summary>
    private async Task<bool> VideoIsInPlaylist(string playlistId, EpisodeResult episode)
    {
        var url = episode.Urls.YouTube;
        if (url == null)
        {
            return false;
        }

        if (string.Equals(YouTubePlaylistIdResolver.Extract(url), playlistId, StringComparison.Ordinal))
        {
            return true;
        }

        var videoId = YouTubeIdResolver.Extract(url);
        if (string.IsNullOrWhiteSpace(videoId))
        {
            return false;
        }

        return await youTubePlaylistMembership.Contains(youTubeService, playlistId, videoId) == true;
    }

    private static bool Add(List<Podcast> podcasts, Podcast? podcast)
    {
        if (podcast != null && podcasts.All(x => x.Id != podcast.Id))
        {
            podcasts.Add(podcast);
            return true;
        }

        return false;
    }

    private static bool Add(List<CatalogueOwner> parents, CatalogueOwner? parent)
    {
        if (parent != null && parents.All(x => x.Id != parent.Id))
        {
            parents.Add(parent);
            return true;
        }

        return false;
    }

    private async Task<IReadOnlyList<CatalogueOwner>> LoadCatalogueOwners()
    {
        var organisations = await newsOrganisationRepository
            .GetAllBy(NewsOrganisationCosmosFilters.HasIndexingOrAdditionalYouTubeChannels()).ToArrayAsync();
        var shows = await tvShowRepository.GetAllBy(x => x.Indexing != null).ToArrayAsync();
        var newsShowStream = newsShowRepository
            .GetAllBy(NewsShowCosmosFilters.HasIndexingOrAdditionalYouTubeChannels());
        var newsShows = newsShowStream is null ? [] : await newsShowStream.ToArrayAsync();

        var orgRemovedById = organisations.ToDictionary(x => x.Id, x => x.IsRemoved());
        var missingOrgIds = newsShows
            .Select(x => x.NewsOrganisationId)
            .Where(id => !orgRemovedById.ContainsKey(id))
            .Distinct()
            .ToArray();
        if (missingOrgIds.Length > 0)
        {
            var extraOrgStream = newsOrganisationRepository.GetAllBy(x => missingOrgIds.Contains(x.Id));
            if (extraOrgStream is not null)
            {
                await foreach (var org in extraOrgStream)
                {
                    orgRemovedById[org.Id] = org.IsRemoved();
                }
            }
        }

        return
        [
            .. organisations.Select(x => new CatalogueOwner(
                x.Id, x.Indexing ?? new CatalogueIndexingSource(), CatalogueParentYouTubeChannels.Of(x), x.IsRemoved())),
            .. shows.Select(x => new CatalogueOwner(
                x.Id, x.Indexing!, CatalogueParentYouTubeChannels.Of(x), x.IsRemoved())),
            .. newsShows.Select(x => new CatalogueOwner(
                x.Id,
                x.Indexing ?? new CatalogueIndexingSource(),
                CatalogueParentYouTubeChannels.Of(x),
                x.IsRemoved() || orgRemovedById.GetValueOrDefault(x.NewsOrganisationId)))
        ];
    }

    /// <summary>The news organisation / TV show that owns the id, with the podcast tie-break (the auto-indexed one).</summary>
    private static CatalogueOwner? FindParent(
        IReadOnlyList<CatalogueOwner> owners,
        Func<CatalogueIndexingSource, bool> owns)
    {
        var matches = owners.Where(x => owns(x.Indexing)).ToArray();
        return FirstAutoOrSingle(matches, x => x.Indexing.IsAutoIndexed);
    }

    private static CatalogueOwner? FindYouTubeParent(IReadOnlyList<CatalogueOwner> owners, string channelId)
    {
        var matches = owners.Where(x => x.YouTubeChannels.Holds(channelId)).ToArray();
        return FirstAutoOrSingle(
            PreferChannelWide(matches, x => x.YouTubeChannels.PlaylistIdOn(channelId)),
            x => x.Indexing.IsAutoIndexed);
    }

    private static T? FirstAutoOrSingle<T>(T[] matches, Func<T, bool> isAutoIndexed) where T : class
    {
        return matches.Length switch
        {
            0 => null,
            1 => matches[0],
            _ => matches.FirstOrDefault(isAutoIndexed)
        };
    }

    private Podcast? GetCurrentIndexed(Podcast[] podcasts) =>
        FirstAutoOrSingle(
            podcasts,
            x => x.IndexAllEpisodes || !string.IsNullOrEmpty(x.EpisodeIncludeTitleRegex));

    private sealed record CatalogueOwner(
        Guid Id,
        CatalogueIndexingSource Indexing,
        CatalogueParentYouTubeChannels YouTubeChannels,
        bool Removed)
    {
        public bool IndexAllEpisodes => Indexing.IndexAllEpisodes;
    }
}
