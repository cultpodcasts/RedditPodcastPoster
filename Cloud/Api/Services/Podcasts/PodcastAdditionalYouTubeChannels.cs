using System.Text.RegularExpressions;
using Api.Models;
using Api.Services.News;
using Api.Services.YouTube;
using RedditPodcastPoster.Models.News;
using RedditPodcastPoster.Models.Podcasts;

namespace Api.Services.Podcasts;

/// <summary>
/// Podcast PATCH rules for <see cref="Podcast.AdditionalYouTubeChannels"/> (#1615): same shape and validation as
/// news <see cref="AdditionalYouTubeChannels"/>, with the main channel taken from <see cref="Podcast.YouTubeChannelId"/>.
/// </summary>
public static partial class PodcastAdditionalYouTubeChannels
{
    public static bool ListRequested(PodcastChangeRequest change) =>
        change.AdditionalYouTubeChannels != null || change.AdditionalYouTubeChannelIds != null;

    public static string FieldName(PodcastChangeRequest change) =>
        change.AdditionalYouTubeChannelIds != null && change.AdditionalYouTubeChannels == null
            ? "additionalYouTubeChannelIds"
            : "additionalYouTubeChannels";

    public static bool ChangeAffectsChannels(PodcastChangeRequest change) =>
        ListRequested(change) || change.YouTubeChannelId != null;

    public static IReadOnlyList<AdditionalYouTubeChannel> Projected(Podcast? podcast, PodcastChangeRequest change)
    {
        if (Requested(podcast, change) is { } requested)
        {
            return AdditionalYouTubeChannel.Normalise(
                requested.Select(x =>
                    AdditionalYouTubeChannel.ForPlaylist(x.YouTubeChannelId ?? string.Empty, x.YouTubePlaylistId))) ?? [];
        }

        return podcast?.AdditionalYouTubeChannels ?? [];
    }

    public static AdditionalYouTubeChannelsRefusal? Check(Podcast podcast, PodcastChangeRequest change)
    {
        if (!ChangeAffectsChannels(change))
        {
            return null;
        }

        if (change.AdditionalYouTubeChannels != null && change.AdditionalYouTubeChannelIds != null)
        {
            return new AdditionalYouTubeChannelsRefusal(
                AdditionalYouTubeChannels.InvalidChannelIdCode,
                "Send additionalYouTubeChannels or the older additionalYouTubeChannelIds, not both.");
        }

        if (Requested(podcast, change) is { } requested)
        {
            var seen = new Dictionary<string, string?>(StringComparer.Ordinal);
            foreach (var entry in requested)
            {
                var channelId = Trimmed(entry.YouTubeChannelId);
                var playlistId = Trimmed(entry.YouTubePlaylistId);
                if (channelId == null)
                {
                    if (playlistId != null)
                    {
                        return new AdditionalYouTubeChannelsRefusal(
                            AdditionalYouTubeChannels.InvalidChannelIdCode,
                            $"An additional YouTube channel with youTubePlaylistId '{playlistId}' has no youTubeChannelId.");
                    }

                    continue;
                }

                if (!ChannelIdPattern().IsMatch(channelId))
                {
                    return new AdditionalYouTubeChannelsRefusal(
                        AdditionalYouTubeChannels.InvalidChannelIdCode,
                        $"'{channelId}' is not a YouTube channel id (UC followed by 22 characters).");
                }

                if (seen.TryGetValue(channelId, out var earlierPlaylistId))
                {
                    if (!string.Equals(earlierPlaylistId, playlistId, StringComparison.Ordinal))
                    {
                        return new AdditionalYouTubeChannelsRefusal(
                            AdditionalYouTubeChannels.InvalidChannelIdCode,
                            $"YouTube channel '{channelId}' is listed more than once with different playlists; list it once.");
                    }

                    continue;
                }

                seen[channelId] = playlistId;
            }
        }

        var additional = Projected(podcast, change);
        var main = change.YouTubeChannelId != null
            ? Trimmed(change.YouTubeChannelId)
            : Trimmed(podcast.YouTubeChannelId);
        if (main != null && additional.Any(x => string.Equals(x.YouTubeChannelId, main, StringComparison.Ordinal)))
        {
            return new AdditionalYouTubeChannelsRefusal(
                AdditionalYouTubeChannels.MainChannelCode,
                $"YouTube channel '{main}' is the main youTubeChannelId; it cannot also be an additional channel.");
        }

        return null;
    }

    public static async Task<AdditionalYouTubeChannelsRefusal?> CheckPlaylists(
        Podcast podcast,
        PodcastChangeRequest change,
        IYouTubePlaylistGuard youTubePlaylistGuard,
        CancellationToken cancellationToken)
    {
        if (!ListRequested(change))
        {
            return null;
        }

        foreach (var channel in Projected(podcast, change))
        {
            if (channel.YouTubePlaylistId is not { } playlistId ||
                string.Equals(StoredPlaylist(podcast, channel.YouTubeChannelId), playlistId, StringComparison.Ordinal))
            {
                continue;
            }

            if (await youTubePlaylistGuard.CheckChannelOwnsPlaylist(
                    channel.YouTubeChannelId, playlistId, cancellationToken) is { IsAllowed: false } refused)
            {
                return new AdditionalYouTubeChannelsRefusal(
                    refused.Code!,
                    $"Additional YouTube channel '{channel.YouTubeChannelId}': {refused.Message}",
                    refused.IsRetryable);
            }
        }

        return null;
    }

    public static void Apply(Podcast podcast, PodcastChangeRequest change)
    {
        if (!ListRequested(change))
        {
            return;
        }

        podcast.AdditionalYouTubeChannels = Projected(podcast, change)
            .Select(channel =>
            {
                if (Stored(podcast, channel.YouTubeChannelId) is { } stored)
                {
                    channel.YouTubeChannelSearchForbidden = stored.YouTubeChannelSearchForbidden;
                    if (string.Equals(stored.YouTubePlaylistId, channel.YouTubePlaylistId, StringComparison.Ordinal))
                    {
                        channel.YouTubePlaylistQueryIsExpensive = stored.YouTubePlaylistQueryIsExpensive;
                    }
                }

                return channel;
            })
            .ToList();
    }

    private static AdditionalYouTubeChannel? Stored(Podcast podcast, string channelId) =>
        podcast.AdditionalYouTubeChannels?.FirstOrDefault(x =>
            string.Equals(x.YouTubeChannelId, channelId, StringComparison.Ordinal));

    private static string? StoredPlaylist(Podcast podcast, string channelId) =>
        Stored(podcast, channelId)?.YouTubePlaylistId;

    private static IReadOnlyList<AdditionalYouTubeChannelChange>? Requested(
        Podcast? podcast,
        PodcastChangeRequest change)
    {
        if (change.AdditionalYouTubeChannels is { } channels)
        {
            return channels.Where(x => x != null).ToList();
        }

        return change.AdditionalYouTubeChannelIds?
            .Select(id => new AdditionalYouTubeChannelChange(
                id, podcast is null ? null : StoredPlaylist(podcast, id)))
            .ToList();
    }

    private static string? Trimmed(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    [GeneratedRegex("^UC[A-Za-z0-9_-]{22}$", RegexOptions.CultureInvariant)]
    private static partial Regex ChannelIdPattern();
}
