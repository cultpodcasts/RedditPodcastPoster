using System.Linq.Expressions;
using Api.Models;
using Api.Services.News;
using Microsoft.Extensions.Logging;
using RedditPodcastPoster.Models.Catalogue;
using RedditPodcastPoster.Models.News;
using RedditPodcastPoster.Models.Podcasts;
using RedditPodcastPoster.Models.TvShows;
using RedditPodcastPoster.Persistence.Abstractions.Episodes;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;

namespace Api.Services.Catalogue;

/// <summary>A service id a PATCH would give to more than one submit target.</summary>
public sealed record ServiceIdConflict(string Field, string Value, IReadOnlyList<Guid> OwnerIds)
{
    public string Message =>
        $"{Field} '{Value}' is already used by {string.Join(", ", OwnerIds)}; URL submission could not tell them apart.";
}

/// <summary>
/// Read-only check run before a news organisation / news show / TV show PATCH stores service ids, so URL submission keeps one
/// owner per id. Only ids the PATCH sets are checked (clearing never conflicts).
/// <list type="bullet">
/// <item>Another news organisation or TV show with the same <c>youTubeChannelId</c>, <c>spotifyId</c> or
/// <c>appleId</c>: conflict. A YouTube channel is held by a parent as its main <c>youTubeChannelId</c> or as one of a news
/// organisation's <c>additionalYouTubeChannels</c> (#1370), whatever playlist scopes it; both kinds of hold conflict,
/// both ways.</item>
/// <item>A podcast with the same <c>spotifyId</c> / <c>appleId</c>, or a channel-wide podcast (no playlist) on the same
/// <c>youTubeChannelId</c>: conflict, because that podcast would win every submit and the parent's id would be dead.</item>
/// <item>A playlist-scoped podcast on the same channel: allowed with a Warning. A show podcast with its own playlist
/// on an outlet's channel is legitimate (for example "Here's the Scoop" on NBC News); submission routes by playlist
/// membership (#1054).</item>
/// </list>
/// Removed podcasts are ignored, as submission ignores them. Each channel of a news organisation's
/// <c>additionalYouTubeChannels</c> (or the older <c>additionalYouTubeChannelIds</c>) is checked like
/// <c>youTubeChannelId</c> (field named as the body sent it).
/// </summary>
public interface IServiceIdsUniqueness
{
    Task<ServiceIdConflict?> FindConflict(Guid parentId, ServiceIdsChange change);

    Task<ServiceIdConflict?> FindConflict(
        Guid parentId,
        ServiceIdsChange change,
        IReadOnlySet<Guid> excludedOwnerIds) =>
        FindConflict(parentId, change);
}

public class ServiceIdsUniqueness(
    INewsOrganisationRepository newsOrganisationRepository,
    ITvShowRepository tvShowRepository,
    INewsShowRepository newsShowRepository,
    IPodcastRepository podcastRepository,
    ILogger<ServiceIdsUniqueness> logger) : IServiceIdsUniqueness
{
    public Task<ServiceIdConflict?> FindConflict(Guid parentId, ServiceIdsChange change) =>
        FindConflict(parentId, change, new HashSet<Guid>());

    public async Task<ServiceIdConflict?> FindConflict(
        Guid parentId,
        ServiceIdsChange change,
        IReadOnlySet<Guid> excludedOwnerIds)
    {
        var channelId = change.YouTubeChannelId?.Trim();
        if (!string.IsNullOrEmpty(channelId) &&
            await FindYouTubeChannelConflict(parentId, "youTubeChannelId", channelId, excludedOwnerIds) is { } channelConflict)
        {
            return channelConflict;
        }

        // Additional channels of a news organisation or a news show are checked like the main channel (#1370 / #1616).
        (IReadOnlyList<AdditionalYouTubeChannelChange>? additionalChannels,
            IReadOnlyList<string>? additionalChannelIds) = change switch
        {
            NewsOrganisationChangeRequest organisationChange =>
                (organisationChange.AdditionalYouTubeChannels, organisationChange.AdditionalYouTubeChannelIds),
            NewsShowChangeRequest showChange =>
                (showChange.AdditionalYouTubeChannels, showChange.AdditionalYouTubeChannelIds),
            _ => (null, null)
        };
        if (AdditionalYouTubeChannelsCore.ListRequested(additionalChannels, additionalChannelIds))
        {
            // A playlist on an additional channel does not share the channel: the channel itself is held once, as the
            // main channel is whatever its playlist.
            var field = AdditionalYouTubeChannelsCore.FieldName(additionalChannels, additionalChannelIds);
            foreach (var additionalChannel in AdditionalYouTubeChannelsCore.Projected(
                         additionalChannels, additionalChannelIds, _ => null, null))
            {
                if (await FindYouTubeChannelConflict(parentId, field, additionalChannel.YouTubeChannelId, excludedOwnerIds) is
                    { } additionalConflict)
                {
                    return additionalConflict;
                }
            }
        }

        var spotifyId = change.SpotifyId?.Trim();
        if (!string.IsNullOrEmpty(spotifyId))
        {
            var owners = await ParentOwners(
                x => x.Id != parentId && x.Indexing != null && x.Indexing.SpotifyId == spotifyId,
                x => x.Id != parentId && x.Indexing != null && x.Indexing.SpotifyId == spotifyId,
                x => x.Id != parentId && x.Indexing != null && x.Indexing.SpotifyId == spotifyId,
                excludedOwnerIds);
            owners.AddRange((await Podcasts(x => x.SpotifyId == spotifyId))
                .Where(p => !excludedOwnerIds.Contains(p.Id))
                .Select(p => p.Id));
            if (owners.Count > 0)
            {
                return new ServiceIdConflict("spotifyId", spotifyId, owners);
            }
        }

        if (change.NullAppleId != true && change.AppleId is { } appleId)
        {
            var owners = await ParentOwners(
                x => x.Id != parentId && x.Indexing != null && x.Indexing.AppleId == appleId,
                x => x.Id != parentId && x.Indexing != null && x.Indexing.AppleId == appleId,
                x => x.Id != parentId && x.Indexing != null && x.Indexing.AppleId == appleId,
                excludedOwnerIds);
            owners.AddRange((await Podcasts(x => x.AppleId == appleId))
                .Where(p => !excludedOwnerIds.Contains(p.Id))
                .Select(p => p.Id));
            if (owners.Count > 0)
            {
                return new ServiceIdConflict("appleId", appleId.ToString(), owners);
            }
        }

        return null;
    }

    private async Task<ServiceIdConflict?> FindYouTubeChannelConflict(
        Guid parentId,
        string field,
        string channelId,
        IReadOnlySet<Guid> excludedOwnerIds)
    {
        // A news organisation or news show holds a channel as its main channel or as one of its own additional
        // channels; a TV show only ever holds its main channel.
        var owners = await ParentOwners(
            NewsOrganisationCosmosFilters.OtherHoldsYouTubeChannel(parentId, channelId),
            x => x.Id != parentId && x.Indexing != null && x.Indexing.YouTubeChannelId == channelId,
            NewsShowCosmosFilters.OtherHoldsYouTubeChannel(parentId, channelId),
            excludedOwnerIds);
        var podcasts = (await Podcasts(PodcastCosmosFilters.HoldsYouTubeChannel(channelId)))
            .Where(p => !excludedOwnerIds.Contains(p.Id))
            .ToList();
        owners.AddRange(podcasts
            .Where(p => CatalogueParentYouTubeChannels.Of(p).ClaimsChannelWide(channelId))
            .Select(p => p.Id));
        if (owners.Count > 0)
        {
            return new ServiceIdConflict(field, channelId, owners);
        }

        foreach (var podcast in podcasts)
        {
            var playlistId = CatalogueParentYouTubeChannels.Of(podcast).PlaylistIdOn(channelId);
            logger.LogWarning(
                "Parent '{ParentId}' shares {Field} '{ChannelId}' with playlist-scoped podcast '{PodcastId}' ('{PodcastName}', playlist '{PlaylistId}'); submission routes by playlist membership.",
                parentId, field, channelId, podcast.Id, podcast.Name, playlistId);
        }

        return null;
    }

    private async Task<List<Guid>> ParentOwners(
        Expression<Func<NewsOrganisation, bool>> organisationMatch,
        Expression<Func<TvShow, bool>> showMatch,
        Expression<Func<NewsShow, bool>> newsShowMatch,
        IReadOnlySet<Guid> excludedOwnerIds)
    {
        var ids = new List<Guid>();
        await foreach (var id in newsOrganisationRepository.GetAllBy(organisationMatch, x => x.Id))
        {
            if (!excludedOwnerIds.Contains(id))
            {
                ids.Add(id);
            }
        }

        await foreach (var id in tvShowRepository.GetAllBy(showMatch, x => x.Id))
        {
            if (!excludedOwnerIds.Contains(id))
            {
                ids.Add(id);
            }
        }

        await foreach (var id in newsShowRepository.GetAllBy(newsShowMatch, x => x.Id))
        {
            if (!excludedOwnerIds.Contains(id))
            {
                ids.Add(id);
            }
        }

        return ids;
    }

    private async Task<List<Podcast>> Podcasts(Expression<Func<Podcast, bool>> match)
    {
        var podcasts = new List<Podcast>();
        await foreach (var podcast in podcastRepository.GetAllBy(match))
        {
            if (!podcast.IsRemoved())
            {
                podcasts.Add(podcast);
            }
        }

        return podcasts;
    }
}
