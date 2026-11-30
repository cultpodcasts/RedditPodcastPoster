using Api.Models;
using Api.Services.Catalogue;
using Api.Services.News;
using Api.Services.YouTube;
using RedditPodcastPoster.Models.News;
using RedditPodcastPoster.Models.Podcasts;

namespace Api.Services.Podcasts;

/// <summary>
/// Podcast PATCH rules for <see cref="Podcast.AdditionalYouTubeChannels"/> (#1615): same shape and validation as
/// news <see cref="AdditionalYouTubeChannels"/>, with the main channel taken from <see cref="Podcast.YouTubeChannelId"/>.
/// Shared core: <see cref="AdditionalYouTubeChannelsCore"/> (#1626).
/// </summary>
public static class PodcastAdditionalYouTubeChannels
{
    public static bool ListRequested(PodcastChangeRequest change) =>
        AdditionalYouTubeChannelsCore.ListRequested(change.AdditionalYouTubeChannels, change.AdditionalYouTubeChannelIds);

    public static string FieldName(PodcastChangeRequest change) =>
        AdditionalYouTubeChannelsCore.FieldName(change.AdditionalYouTubeChannels, change.AdditionalYouTubeChannelIds);

    public static bool ChangeAffectsChannels(PodcastChangeRequest change) =>
        ListRequested(change) || change.YouTubeChannelId != null;

    public static IReadOnlyList<AdditionalYouTubeChannel> Projected(Podcast? podcast, PodcastChangeRequest change) =>
        AdditionalYouTubeChannelsCore.Projected(
            change.AdditionalYouTubeChannels,
            change.AdditionalYouTubeChannelIds,
            podcast is null ? null : id => StoredPlaylist(podcast, id),
            podcast?.AdditionalYouTubeChannels);

    public static AdditionalYouTubeChannelsRefusal? Check(Podcast podcast, PodcastChangeRequest change)
    {
        var main = change.YouTubeChannelId != null
            ? change.YouTubeChannelId
            : podcast.YouTubeChannelId;
        return AdditionalYouTubeChannelsCore.Check(
            change.AdditionalYouTubeChannels,
            change.AdditionalYouTubeChannelIds,
            ChangeAffectsChannels(change),
            main,
            id => StoredPlaylist(podcast, id),
            podcast.AdditionalYouTubeChannels);
    }

    public static Task<AdditionalYouTubeChannelsRefusal?> CheckPlaylists(
        Podcast podcast,
        PodcastChangeRequest change,
        IYouTubePlaylistGuard youTubePlaylistGuard,
        CancellationToken cancellationToken)
    {
        if (!ListRequested(change))
        {
            return Task.FromResult<AdditionalYouTubeChannelsRefusal?>(null);
        }

        return AdditionalYouTubeChannelsCore.CheckPlaylists(
            Projected(podcast, change),
            id => StoredPlaylist(podcast, id),
            youTubePlaylistGuard,
            cancellationToken);
    }

    public static void Apply(Podcast podcast, PodcastChangeRequest change)
    {
        if (!ListRequested(change))
        {
            return;
        }

        podcast.AdditionalYouTubeChannels = AdditionalYouTubeChannelsCore.WithPreservedFlags(
            Projected(podcast, change),
            id => Stored(podcast, id));
    }

    private static AdditionalYouTubeChannel? Stored(Podcast podcast, string channelId) =>
        podcast.AdditionalYouTubeChannels?.FirstOrDefault(x =>
            string.Equals(x.YouTubeChannelId, channelId, StringComparison.Ordinal));

    private static string? StoredPlaylist(Podcast podcast, string channelId) =>
        Stored(podcast, channelId)?.YouTubePlaylistId;
}
