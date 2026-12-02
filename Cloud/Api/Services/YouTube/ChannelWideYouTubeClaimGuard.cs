using System.Linq.Expressions;
using Microsoft.Extensions.Logging;
using RedditPodcastPoster.Models.Catalogue;
using RedditPodcastPoster.Models.News;
using RedditPodcastPoster.Models.TvShows;
using RedditPodcastPoster.Persistence.Abstractions.Episodes;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;

namespace Api.Services.YouTube;

public class ChannelWideYouTubeClaimGuard(
    IPodcastRepository podcastRepository,
    INewsOrganisationRepository newsOrganisationRepository,
    ITvShowRepository tvShowRepository,
    INewsShowRepository newsShowRepository,
    ILogger<ChannelWideYouTubeClaimGuard> logger) : IChannelWideYouTubeClaimGuard
{
    public Task<ChannelWideYouTubeClaimConflict?> Check(
        Guid entityId,
        ChannelWideYouTubeClaimKind kind,
        string? projectedChannelId,
        string? projectedPlaylistId,
        bool projectedRemoved,
        CancellationToken cancellationToken = default) =>
        Check(entityId, kind, projectedChannelId, projectedPlaylistId, projectedRemoved, new HashSet<Guid>(), cancellationToken);

    public async Task<ChannelWideYouTubeClaimConflict?> Check(
        Guid entityId,
        ChannelWideYouTubeClaimKind kind,
        string? projectedChannelId,
        string? projectedPlaylistId,
        bool projectedRemoved,
        IReadOnlySet<Guid> excludedEntityIds,
        CancellationToken cancellationToken = default)
    {
        if (projectedRemoved)
        {
            return null;
        }

        var channelId = projectedChannelId?.Trim();
        if (string.IsNullOrEmpty(channelId) || !string.IsNullOrWhiteSpace(projectedPlaylistId))
        {
            return null;
        }

        var conflicting = new List<Guid>();

        // Other podcasts (main or additionalYouTubeChannels, #1615): always check when this claim is channel-wide,
        // including when the entity being saved is itself a podcast (two channel-wide podcasts must not share a
        // channel). News/TV edits already needed this; podcast edits need OtherHolds so self is excluded.
        var podcastMatch = kind == ChannelWideYouTubeClaimKind.Podcast
            ? PodcastCosmosFilters.OtherHoldsYouTubeChannel(entityId, channelId)
            : PodcastCosmosFilters.HoldsYouTubeChannel(channelId);
        await foreach (var podcast in podcastRepository.GetAllBy(podcastMatch)
                           .WithCancellation(cancellationToken))
        {
            if (excludedEntityIds.Contains(podcast.Id) ||
                podcast.IsRemoved() ||
                !CatalogueParentYouTubeChannels.Of(podcast).ClaimsChannelWide(channelId))
            {
                continue;
            }

            conflicting.Add(podcast.Id);
        }

        if (kind != ChannelWideYouTubeClaimKind.NewsOrganisation)
        {
            var match = NewsOrganisationCosmosFilters.OtherHoldsYouTubeChannel(entityId, channelId);
            await foreach (var organisation in newsOrganisationRepository.GetAllBy(match)
                               .WithCancellation(cancellationToken))
            {
                // An additional channel (#1370) is channel-wide unless its own playlist scopes it; the main playlist
                // never scopes it.
                if (excludedEntityIds.Contains(organisation.Id) ||
                    organisation.IsRemoved() ||
                    !CatalogueParentYouTubeChannels.Of(organisation).ClaimsChannelWide(channelId))
                {
                    continue;
                }

                conflicting.Add(organisation.Id);
            }
        }

        if (kind != ChannelWideYouTubeClaimKind.TvShow)
        {
            Expression<Func<TvShow, bool>> match = x =>
                x.Id != entityId && x.Indexing != null && x.Indexing.YouTubeChannelId == channelId;
            await foreach (var show in tvShowRepository.GetAllBy(match).WithCancellation(cancellationToken))
            {
                if (excludedEntityIds.Contains(show.Id) ||
                    show.IsRemoved() ||
                    !string.IsNullOrWhiteSpace(show.Indexing?.YouTubePlaylistId))
                {
                    continue;
                }

                conflicting.Add(show.Id);
            }
        }

        if (kind != ChannelWideYouTubeClaimKind.NewsShow)
        {
            var match = NewsShowCosmosFilters.OtherHoldsYouTubeChannel(entityId, channelId);
            await foreach (var show in newsShowRepository.GetAllBy(match).WithCancellation(cancellationToken))
            {
                // An additional channel (#1616) is channel-wide unless its own playlist scopes it; the main playlist
                // never scopes it.
                if (excludedEntityIds.Contains(show.Id) ||
                    show.IsRemoved() ||
                    !CatalogueParentYouTubeChannels.Of(show).ClaimsChannelWide(channelId))
                {
                    continue;
                }

                conflicting.Add(show.Id);
            }
        }

        if (conflicting.Count == 0)
        {
            return null;
        }

        var conflict = new ChannelWideYouTubeClaimConflict(channelId, conflicting);
        logger.LogWarning(
            "Channel-wide YouTube claim refused for {Kind} '{EntityId}' on channel '{ChannelId}': conflicts with {ConflictingIds}.",
            kind, entityId, channelId, string.Join(", ", conflicting));
        return conflict;
    }
}
