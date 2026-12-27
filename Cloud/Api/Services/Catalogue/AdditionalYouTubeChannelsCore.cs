using System.Text.RegularExpressions;
using Api.Models;
using Api.Services.News;
using Api.Services.YouTube;
using RedditPodcastPoster.Models.News;

namespace Api.Services.Catalogue;

/// <summary>
/// Shared PATCH validation for parent <c>additionalYouTubeChannels</c> (news #1370, podcast #1615 / #1626):
/// both-forms refuse, UC+22 ids, duplicate-playlist conflict, main∉additional, playlist ownership, flag preserve.
/// Callers supply the main-channel id after the PATCH and a stored-channel lookup.
/// </summary>
public static partial class AdditionalYouTubeChannelsCore
{
    /// <summary>True when the PATCH sends a list of additional channels (either form).</summary>
    public static bool ListRequested(
        IReadOnlyList<AdditionalYouTubeChannelChange>? channels,
        IReadOnlyList<string>? ids) =>
        channels != null || ids != null;

    /// <summary>The body field the PATCH used for the list, for messages.</summary>
    public static string FieldName(
        IReadOnlyList<AdditionalYouTubeChannelChange>? channels,
        IReadOnlyList<string>? ids) =>
        ids != null && channels == null
            ? "additionalYouTubeChannelIds"
            : "additionalYouTubeChannels";

    /// <summary>
    /// The additional channels after the PATCH (channel and playlist ids only). In the ids-only form a channel already
    /// stored keeps its playlist via <paramref name="storedPlaylistForId"/>; pass null to ignore stored playlists.
    /// </summary>
    public static IReadOnlyList<AdditionalYouTubeChannel> Projected(
        IReadOnlyList<AdditionalYouTubeChannelChange>? channels,
        IReadOnlyList<string>? ids,
        Func<string, string?>? storedPlaylistForId,
        IReadOnlyList<AdditionalYouTubeChannel>? existingWhenNoRequest)
    {
        if (Requested(channels, ids, storedPlaylistForId) is { } requested)
        {
            return AdditionalYouTubeChannel.Normalise(
                requested.Select(x =>
                    AdditionalYouTubeChannel.ForPlaylist(x.YouTubeChannelId ?? string.Empty, x.YouTubePlaylistId))) ?? [];
        }

        return existingWhenNoRequest ?? [];
    }

    /// <summary>Null when the projected channels may be stored; otherwise the 400 refusal. Makes no YouTube call.</summary>
    public static AdditionalYouTubeChannelsRefusal? Check(
        IReadOnlyList<AdditionalYouTubeChannelChange>? channels,
        IReadOnlyList<string>? ids,
        bool changeAffectsChannels,
        string? mainChannelIdAfterPatch,
        Func<string, string?>? storedPlaylistForId,
        IReadOnlyList<AdditionalYouTubeChannel>? existingWhenNoRequest)
    {
        if (!changeAffectsChannels)
        {
            return null;
        }

        if (channels != null && ids != null)
        {
            return new AdditionalYouTubeChannelsRefusal(
                AdditionalYouTubeChannels.InvalidChannelIdCode,
                "Send additionalYouTubeChannels or the older additionalYouTubeChannelIds, not both.");
        }

        if (Requested(channels, ids, storedPlaylistForId) is { } requested)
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

        var additional = Projected(channels, ids, storedPlaylistForId, existingWhenNoRequest);
        var main = Trimmed(mainChannelIdAfterPatch);
        if (main != null && additional.Any(x => string.Equals(x.YouTubeChannelId, main, StringComparison.Ordinal)))
        {
            return new AdditionalYouTubeChannelsRefusal(
                AdditionalYouTubeChannels.MainChannelCode,
                $"YouTube channel '{main}' is the main youTubeChannelId; it cannot also be an additional channel.");
        }

        return null;
    }

    /// <summary>
    /// Null when every new or changed playlist may be stored (same codes as the main-channel playlist guard).
    /// </summary>
    public static async Task<AdditionalYouTubeChannelsRefusal?> CheckPlaylists(
        IReadOnlyList<AdditionalYouTubeChannel> projected,
        Func<string, string?> storedPlaylistForId,
        IYouTubePlaylistGuard youTubePlaylistGuard,
        CancellationToken cancellationToken)
    {
        foreach (var channel in projected)
        {
            if (channel.YouTubePlaylistId is not { } playlistId ||
                string.Equals(storedPlaylistForId(channel.YouTubeChannelId), playlistId, StringComparison.Ordinal))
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

    /// <summary>
    /// Copies indexer-owned flags from stored channels onto the projected list (expensive-query only while playlist unchanged).
    /// </summary>
    public static List<AdditionalYouTubeChannel> WithPreservedFlags(
        IReadOnlyList<AdditionalYouTubeChannel> projected,
        Func<string, AdditionalYouTubeChannel?> storedForChannelId) =>
        projected
            .Select(channel =>
            {
                if (storedForChannelId(channel.YouTubeChannelId) is { } stored)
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

    private static IReadOnlyList<AdditionalYouTubeChannelChange>? Requested(
        IReadOnlyList<AdditionalYouTubeChannelChange>? channels,
        IReadOnlyList<string>? ids,
        Func<string, string?>? storedPlaylistForId)
    {
        if (channels is { } list)
        {
            return list.Where(x => x != null).ToList();
        }

        // Ids-only cannot express a playlist: keep stored playlist when looking up.
        return ids?
            .Select(id => new AdditionalYouTubeChannelChange(
                id, storedPlaylistForId?.Invoke(id)))
            .ToList();
    }

    private static string? Trimmed(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    [GeneratedRegex("^UC[A-Za-z0-9_-]{22}$", RegexOptions.CultureInvariant)]
    private static partial Regex ChannelIdPattern();
}
