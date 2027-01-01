using Microsoft.Extensions.Logging;
using RedditPodcastPoster.Models.Catalogue;
using RedditPodcastPoster.Models.News;
using RedditPodcastPoster.Persistence.Abstractions.Episodes;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using RedditPodcastPoster.PodcastServices.Abstractions.Models;
using RedditPodcastPoster.PodcastServices.YouTube.Clients;
using RedditPodcastPoster.PodcastServices.YouTube.Playlist;
using RedditPodcastPoster.UrlSubmission.Models;

namespace RedditPodcastPoster.UrlSubmission.Services;

public interface ICatalogueParentLookup
{
    /// <summary>The news organisation, news show or TV show with this id (a curator targeting a parent by id).</summary>
    Task<CatalogueParentMatch?> FindById(Guid id);

    /// <summary>The <paramref name="kind"/> row with this id only (an explicit parent target).</summary>
    Task<CatalogueParentMatch?> FindById(CatalogueParentKind kind, Guid id);

    /// <summary>Case-insensitive name match across news organisations, news shows and TV shows. Many → <see cref="AmbiguousParentNameException"/>.</summary>
    Task<CatalogueParentMatch?> FindByName(string name);

    /// <summary>
    /// The parent whose <c>indexing</c> holds the URL's channel / show id (a YouTube channel id matches the main
    /// <c>youTubeChannelId</c> or one of a news organisation's own <c>additionalYouTubeChannels</c>, #1370). Many → after the podcast tie-breaks
    /// (no playlist, then the single auto-indexed one) → <see cref="AmbiguousParentNameException"/>.
    /// Without a video URL, a channel-wide claim wins over playlist-scoped peers (same as podcasts).
    /// A channel-wide holder whose name is not the YouTube channel title loses to the single live parent with that
    /// exact title (#1568), except when the channel-id owner holds the channel as an
    /// <c>additionalYouTubeChannels</c> entry (desk + brand channel — keep the desk; do not steal to a foreign namesake).
    /// </summary>
    Task<CatalogueParentMatch?> FindByOwner(EpisodeUrlOwnerIds ids);

    /// <summary>
    /// Like <see cref="FindByOwner(EpisodeUrlOwnerIds)"/> for a YouTube video: a playlist-scoped parent whose
    /// playlist contains the video wins over a channel-wide peer on the same channel. Membership that cannot be
    /// checked fails closed. Spotify / Apple owner ids ignore <paramref name="url"/>.
    /// </summary>
    Task<CatalogueParentMatch?> FindByOwner(EpisodeUrlOwnerIds ids, Uri url, IndexingContext indexingContext);

    /// <summary>
    /// Fallback when no parent's <c>indexing</c> holds a YouTube channel id: the news organisation, news show or TV show whose
    /// name is the channel title (case-insensitive, exact) and which claims no YouTube channel yet (no
    /// <c>indexing</c>, or an empty <c>youTubeChannelId</c> and no <c>additionalYouTubeChannels</c>). Parents already claiming a channel, and removed parents
    /// (a name is too weak to block a submit on a removed parent), are skipped.
    /// Many → <see cref="AmbiguousParentNameException"/>.
    /// </summary>
    Task<CatalogueParentMatch?> FindUnclaimedByYouTubeChannelTitle(string channelTitle);
}

/// <summary>
/// Finds the <see cref="CatalogueParentMatch"/> a URL should go to instead of a podcast. Ids come from
/// <see cref="CatalogueIndexingSource"/> (RPP #1050), set by kind transfer or the curator PATCH.
/// </summary>
public class CatalogueParentLookup(
    INewsOrganisationRepository newsOrganisations,
    ITvShowRepository tvShows,
    INewsShowRepository newsShows,
    IYouTubeServiceWrapper youTubeService,
    IYouTubePlaylistMembership youTubePlaylistMembership,
    ILogger<CatalogueParentLookup> logger) : ICatalogueParentLookup
{
    private const string MixedKind = "CatalogueParent";

    public async Task<CatalogueParentMatch?> FindById(Guid id)
    {
        var organisation = await newsOrganisations.GetNewsOrganisation(id);
        if (organisation != null)
        {
            return CatalogueParentMatch.For(organisation);
        }

        var show = await tvShows.GetTvShow(id);
        if (show != null)
        {
            return CatalogueParentMatch.For(show);
        }

        var newsShow = await newsShows.GetNewsShow(id);
        return newsShow == null ? null : await MatchNewsShow(newsShow);
    }

    public async Task<CatalogueParentMatch?> FindById(CatalogueParentKind kind, Guid id)
    {
        if (kind == CatalogueParentKind.NewsOrganisation)
        {
            var organisation = await newsOrganisations.GetNewsOrganisation(id);
            return organisation == null ? null : CatalogueParentMatch.For(organisation);
        }

        if (kind == CatalogueParentKind.NewsShow)
        {
            var newsShow = await newsShows.GetNewsShow(id);
            return newsShow == null ? null : await MatchNewsShow(newsShow);
        }

        if (kind != CatalogueParentKind.TvShow)
        {
            return null;
        }

        var show = await tvShows.GetTvShow(id);
        return show == null ? null : CatalogueParentMatch.For(show);
    }

    public async Task<CatalogueParentMatch?> FindByName(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return null;
        }

        var organisations = await PublisherNameAttachLookup.FindByName(newsOrganisations, name);
        var shows = await PublisherNameAttachLookup.FindByName(tvShows, name);
        var newsShowsByName = await PublisherNameAttachLookup.FindByName(newsShows, name);
        var matchedNewsShows = await MatchNewsShows(newsShowsByName);
        var matches = organisations.Select(CatalogueParentMatch.For)
            .Concat(shows.Select(CatalogueParentMatch.For))
            .Concat(matchedNewsShows)
            .ToList();
        return Single(matches, name.Trim());
    }

    public Task<CatalogueParentMatch?> FindByOwner(EpisodeUrlOwnerIds ids) =>
        FindByOwnerCore(ids, url: null, indexingContext: null);

    public Task<CatalogueParentMatch?> FindByOwner(
        EpisodeUrlOwnerIds ids,
        Uri url,
        IndexingContext indexingContext) =>
        FindByOwnerCore(ids, url, indexingContext);

    private async Task<CatalogueParentMatch?> FindByOwnerCore(
        EpisodeUrlOwnerIds ids,
        Uri? url,
        IndexingContext? indexingContext)
    {
        if (ids.IsEmpty)
        {
            return null;
        }

        var matches = new List<CatalogueParentMatch>();
        if (!string.IsNullOrWhiteSpace(ids.YouTubeChannelId))
        {
            var channelId = ids.YouTubeChannelId;
            matches.AddRange((await SafeList(newsOrganisations.GetAllBy(NewsOrganisationCosmosFilters.HoldsYouTubeChannel(channelId))))
                .Select(CatalogueParentMatch.For));
            matches.AddRange((await SafeList(tvShows.GetAllBy(x => x.Indexing != null && x.Indexing.YouTubeChannelId == channelId)))
                .Select(CatalogueParentMatch.For));
            var channelNewsShows = await SafeList(newsShows.GetAllBy(NewsShowCosmosFilters.HoldsYouTubeChannel(channelId)));
            matches.AddRange(await MatchNewsShows(channelNewsShows));
            if (matches.Count > 1)
            {
                matches = await ResolveYouTubeChannelTie(matches, channelId, url, indexingContext);
            }

            var owner = Single(matches, channelId);
            return await PreferExactChannelTitleOverMismatchedChannelWide(
                owner, channelId, ids.YouTubeChannelTitle);
        }

        if (!string.IsNullOrWhiteSpace(ids.SpotifyShowId))
        {
            var spotifyId = ids.SpotifyShowId;
            matches.AddRange((await SafeList(newsOrganisations.GetAllBy(x => x.Indexing != null && x.Indexing.SpotifyId == spotifyId)))
                .Select(CatalogueParentMatch.For));
            matches.AddRange((await SafeList(tvShows.GetAllBy(x => x.Indexing != null && x.Indexing.SpotifyId == spotifyId)))
                .Select(CatalogueParentMatch.For));
            var spotifyNewsShows = await SafeList(newsShows.GetAllBy(x => x.Indexing != null && x.Indexing.SpotifyId == spotifyId));
            matches.AddRange(await MatchNewsShows(spotifyNewsShows));
            return Single(matches, spotifyId);
        }

        var appleId = ids.ApplePodcastId!.Value;
        matches.AddRange((await SafeList(newsOrganisations.GetAllBy(x => x.Indexing != null && x.Indexing.AppleId == appleId)))
            .Select(CatalogueParentMatch.For));
        matches.AddRange((await SafeList(tvShows.GetAllBy(x => x.Indexing != null && x.Indexing.AppleId == appleId)))
            .Select(CatalogueParentMatch.For));
        var appleNewsShows = await SafeList(newsShows.GetAllBy(x => x.Indexing != null && x.Indexing.AppleId == appleId));
        matches.AddRange(await MatchNewsShows(appleNewsShows));
        return Single(matches, appleId.ToString());
    }

    /// <summary>
    /// With a video URL: playlist-scoped parents that contain the video win (same idea as
    /// <c>PodcastService.MatchYouTubeChannelOwner</c>). Without a URL: channel-wide peers win over playlist-scoped.
    /// A parent holding the channel as an additional channel is scoped there by that channel's own optional playlist
    /// (<see cref="CatalogueParentYouTubeChannels.PlaylistIdOn"/>), never by its main playlist.
    /// </summary>
    private async Task<List<CatalogueParentMatch>> ResolveYouTubeChannelTie(
        List<CatalogueParentMatch> matches,
        string channelId,
        Uri? url,
        IndexingContext? indexingContext)
    {
        var channelWide = matches.Where(x => string.IsNullOrWhiteSpace(x.YouTubeChannels.PlaylistIdOn(channelId)))
            .ToList();
        var playlistScoped = matches.Where(x => !string.IsNullOrWhiteSpace(x.YouTubeChannels.PlaylistIdOn(channelId)))
            .ToList();

        if (url is not null && indexingContext is not null && playlistScoped.Count > 0)
        {
            var containing = new List<CatalogueParentMatch>();
            var unknown = new List<CatalogueParentMatch>();
            foreach (var candidate in playlistScoped)
            {
                var inPlaylist = await youTubePlaylistMembership.IsVideoInPlaylist(
                    youTubeService, candidate.YouTubeChannels.PlaylistIdOn(channelId)!, url,
                    indexingContext.SkipYouTubeUrlResolving);
                if (inPlaylist == true)
                {
                    containing.Add(candidate);
                }
                else if (inPlaylist is null)
                {
                    unknown.Add(candidate);
                }
            }

            if (containing.Count == 1)
            {
                return containing;
            }

            if (containing.Count > 1)
            {
                return ApplyAutoIndexTieBreak(containing);
            }

            if (unknown.Count > 0)
            {
                var ids = string.Join(", ", unknown.Select(x => $"'{x.Parent.Id}'"));
                var message =
                    $"Could not check whether '{url}' is in the playlist of catalogue parent(s) {ids} on youtube-channel-id '{channelId}'. Retry, or submit with a news organisation or TV show name.";
                logger.LogError(message);
                throw new InvalidOperationException(message);
            }

            // Every playlist-scoped candidate is a confirmed miss — never return them (auto-index must not
            // pick a playlist that does not contain the video). Channel-wide peers only; empty → null.
            return ApplyAutoIndexTieBreak(channelWide);
        }

        if (channelWide.Count > 0)
        {
            matches = channelWide;
        }

        return ApplyAutoIndexTieBreak(matches);
    }

    private static List<CatalogueParentMatch> ApplyAutoIndexTieBreak(List<CatalogueParentMatch> matches)
    {
        if (matches.Count > 1 && matches.Count(x => x.Indexing?.IsAutoIndexed == true) == 1)
        {
            return matches.Where(x => x.Indexing?.IsAutoIndexed == true).ToList();
        }

        return matches;
    }

    /// <summary>
    /// When a channel-wide parent holds the YouTube channel id but its name is not the channel title, and exactly
    /// one live news organisation / TV show has that exact title, prefer the name match (Times Radio shape: the
    /// real Times Radio channel id was stored on The Times and The Sunday Times while Times Radio held a stale
    /// id — #1568). Playlist-scoped owners that already won via membership are left alone. Ambiguous title names
    /// keep the channel-id owner. A desk that holds the channel as an <c>additionalYouTubeChannels</c> entry keeps
    /// it (Nine + A Current Affair channel → 9 News Australia, not a US namesake titled like the channel — #1609).
    /// </summary>
    private async Task<CatalogueParentMatch?> PreferExactChannelTitleOverMismatchedChannelWide(
        CatalogueParentMatch? owner,
        string channelId,
        string? channelTitle)
    {
        if (owner == null || string.IsNullOrWhiteSpace(channelTitle))
        {
            return owner;
        }

        if (!string.IsNullOrWhiteSpace(owner.YouTubeChannels.PlaylistIdOn(channelId)))
        {
            return owner;
        }

        // Curator attached this channel as an additional brand channel on the desk — do not rewrite to a
        // same-named foreign org (#1609 AU A Current Affair on 9 vs US Twentieth Television).
        if (owner.YouTubeChannels.HoldsAsAdditional(channelId))
        {
            return owner;
        }

        var title = channelTitle.Trim();
        if (string.Equals(owner.Parent.Name.Trim(), title, StringComparison.OrdinalIgnoreCase))
        {
            return owner;
        }

        CatalogueParentMatch? byName;
        try
        {
            byName = await FindByName(title);
        }
        catch (AmbiguousParentNameException)
        {
            return owner;
        }

        if (byName == null || byName.Parent.Id == owner.Parent.Id || byName.IsRemoved)
        {
            return owner;
        }

        logger.LogWarning(
            "YouTube channel '{ChannelId}' titled '{Title}' is claimed channel-wide by {OwnerKind} '{OwnerName}' ({OwnerId}), but exact name match {TitleKind} '{TitleName}' ({TitleId}) takes the URL. Channel ids look misassigned — fix indexing via admin API.",
            channelId, title, owner.Kind, owner.Parent.Name, owner.Parent.Id, byName.Kind, byName.Parent.Name,
            byName.Parent.Id);
        return byName;
    }

    public async Task<CatalogueParentMatch?> FindUnclaimedByYouTubeChannelTitle(string channelTitle)
    {
        if (string.IsNullOrWhiteSpace(channelTitle))
        {
            return null;
        }

        var title = channelTitle.Trim();
        var organisations = await PublisherNameAttachLookup.FindByName(newsOrganisations, title);
        var shows = await PublisherNameAttachLookup.FindByName(tvShows, title);
        var newsShowsByTitle = await PublisherNameAttachLookup.FindByName(newsShows, title);
        var matchedNewsShows = await MatchNewsShows(newsShowsByTitle);
        var matches = organisations.Select(CatalogueParentMatch.For)
            .Concat(shows.Select(CatalogueParentMatch.For))
            .Concat(matchedNewsShows)
            .Where(x => !x.IsRemoved && x.YouTubeChannels.All().Count == 0)
            .ToList();
        return Single(matches, title);
    }

    private async Task<CatalogueParentMatch> MatchNewsShow(NewsShow show) =>
        CatalogueParentMatch.For(show, await IsOwningOrganisationRemoved(show.NewsOrganisationId));

    private async Task<IReadOnlyList<CatalogueParentMatch>> MatchNewsShows(
        IReadOnlyList<NewsShow> shows)
    {
        if (shows.Count == 0)
        {
            return [];
        }

        var removedByOrgId = new Dictionary<Guid, bool>();
        var orgIds = shows.Select(s => s.NewsOrganisationId).Distinct().ToList();
        var stream = newsOrganisations.GetAllBy(x => orgIds.Contains(x.Id));
        if (stream is not null)
        {
            await foreach (var org in stream)
            {
                removedByOrgId[org.Id] = org.IsRemoved();
            }
        }

        var matches = new List<CatalogueParentMatch>(shows.Count);
        foreach (var show in shows)
        {
            if (!removedByOrgId.TryGetValue(show.NewsOrganisationId, out var removed))
            {
                removed = await IsOwningOrganisationRemoved(show.NewsOrganisationId);
                removedByOrgId[show.NewsOrganisationId] = removed;
            }

            matches.Add(CatalogueParentMatch.For(show, removed));
        }

        return matches;
    }

    private async Task<bool> IsOwningOrganisationRemoved(Guid newsOrganisationId) =>
        (await newsOrganisations.GetNewsOrganisation(newsOrganisationId))?.IsRemoved() == true;

    private static async Task<IReadOnlyList<T>> SafeList<T>(IAsyncEnumerable<T>? stream) =>
        stream is null ? [] : await stream.ToListAsync();

    private CatalogueParentMatch? Single(IReadOnlyList<CatalogueParentMatch> matches, string key)
    {
        if (matches.Count <= 1)
        {
            return matches.SingleOrDefault();
        }

        var kinds = matches.Select(x => x.ContentKind).Distinct().ToArray();
        var ids = matches.Select(x => x.Parent.Id).ToArray();
        logger.LogWarning(
            "'{Key}' matches {Count} news organisations / TV shows; refusing to pick one. Ids: {Ids}.",
            key, matches.Count, string.Join(", ", ids));
        throw new AmbiguousParentNameException(kinds.Length == 1 ? kinds[0] : MixedKind, key, ids);
    }
}
