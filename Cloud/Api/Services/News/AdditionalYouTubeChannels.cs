using Api.Models;
using Api.Services.Catalogue;
using Api.Services.YouTube;
using RedditPodcastPoster.Models.News;

namespace Api.Services.News;

/// <summary>
/// A news organisation PATCH whose additional YouTube channels cannot be stored. 400, or 503 when
/// <paramref name="IsRetryable"/> (a playlist lookup failed).
/// </summary>
public sealed record AdditionalYouTubeChannelsRefusal(string Code, string Message, bool IsRetryable = false);

/// <summary>
/// The news organisation PATCH rules for <see cref="NewsOrganisation.AdditionalYouTubeChannels"/> (#1370): an outlet with more than
/// one YouTube channel (for example a main channel and an archive channel) indexes and owns each of them, as a whole
/// channel or through that channel's own optional playlist. The body sends <c>additionalYouTubeChannels</c>
/// (<c>[{ youTubeChannelId, youTubePlaylistId? }]</c>) or the older <c>additionalYouTubeChannelIds</c> (ids only), never
/// both. Only <c>additionalYouTubeChannels</c> sets or clears a playlist: in the ids-only form a channel that is already
/// stored keeps its playlist and flags, and a new id is a whole channel. A list replaces the stored list (an id left out
/// is removed) and <c>[]</c> clears it; ids and playlists are trimmed,
/// entries with neither are dropped and an exact repeat is dropped. Each channel id must look like a YouTube channel id
/// (<c>UC</c> + 22 characters), so a handle or URL pasted by mistake is refused instead of silently indexing nothing,
/// and none may be the organisation's main channel after the PATCH. A new or changed playlist must exist and belong to
/// its channel (<see cref="CheckPlaylists"/>), with the main-channel playlist error codes. The indexer's per-channel
/// flags are kept for a channel that stays (the expensive-query flag only while its playlist is unchanged).
/// Shared core: <see cref="AdditionalYouTubeChannelsCore"/> (#1626).
/// </summary>
public static class AdditionalYouTubeChannels
{
    public const string InvalidChannelIdCode = "invalidAdditionalYouTubeChannelId";

    public const string MainChannelCode = "additionalYouTubeChannelIsMainChannel";

    /// <summary>True when the PATCH sends a list of additional channels (either form).</summary>
    public static bool ListRequested(NewsOrganisationChangeRequest change) =>
        AdditionalYouTubeChannelsCore.ListRequested(change.AdditionalYouTubeChannels, change.AdditionalYouTubeChannelIds);

    /// <summary>The body field the PATCH used for the list, for messages.</summary>
    public static string FieldName(NewsOrganisationChangeRequest change) =>
        AdditionalYouTubeChannelsCore.FieldName(change.AdditionalYouTubeChannels, change.AdditionalYouTubeChannelIds);

    /// <summary>True when the PATCH touches the main or the additional channels, so the rules must be checked.</summary>
    public static bool ChangeAffectsChannels(NewsOrganisationChangeRequest change) =>
        ListRequested(change) || change.YouTubeChannelId != null;

    /// <summary>
    /// The additional channels the organisation will hold after the PATCH (channel and playlist ids only). In the ids-only
    /// form a channel already on <paramref name="organisation"/> keeps its stored playlist; pass null to ignore stored
    /// playlists (channel ids only).
    /// </summary>
    public static IReadOnlyList<AdditionalYouTubeChannel> Projected(
        NewsOrganisation? organisation,
        NewsOrganisationChangeRequest change) =>
        AdditionalYouTubeChannelsCore.Projected(
            change.AdditionalYouTubeChannels,
            change.AdditionalYouTubeChannelIds,
            organisation is null ? null : id => organisation.AdditionalYouTubeChannelFor(id)?.YouTubePlaylistId,
            organisation?.AdditionalYouTubeChannels);

    /// <summary>Null when the projected channels may be stored; otherwise the 400 refusal. Makes no YouTube call.</summary>
    public static AdditionalYouTubeChannelsRefusal? Check(
        NewsOrganisation organisation,
        NewsOrganisationChangeRequest change)
    {
        var main = change.YouTubeChannelId != null
            ? change.YouTubeChannelId
            : organisation.Indexing?.YouTubeChannelId;
        return AdditionalYouTubeChannelsCore.Check(
            change.AdditionalYouTubeChannels,
            change.AdditionalYouTubeChannelIds,
            ChangeAffectsChannels(change),
            main,
            id => organisation.AdditionalYouTubeChannelFor(id)?.YouTubePlaylistId,
            organisation.AdditionalYouTubeChannels);
    }

    /// <summary>
    /// Null when every new or changed playlist on an additional channel may be stored: it must be a well-formed playlist
    /// id that exists and is owned by that channel (one playlists.list per new playlist; an unchanged playlist costs no
    /// quota). Otherwise the refusal with the main-channel playlist codes: <c>youTubePlaylistIdInvalid</c>,
    /// <c>youTubePlaylistNotFound</c>, <c>youTubePlaylistChannelMismatch</c> (400), or a retryable
    /// <c>youTubePlaylistLookupFailed</c> (503).
    /// </summary>
    public static Task<AdditionalYouTubeChannelsRefusal?> CheckPlaylists(
        NewsOrganisation organisation,
        NewsOrganisationChangeRequest change,
        IYouTubePlaylistGuard youTubePlaylistGuard,
        CancellationToken cancellationToken)
    {
        if (!ListRequested(change))
        {
            return Task.FromResult<AdditionalYouTubeChannelsRefusal?>(null);
        }

        return AdditionalYouTubeChannelsCore.CheckPlaylists(
            Projected(organisation, change),
            id => organisation.AdditionalYouTubeChannelFor(id)?.YouTubePlaylistId,
            youTubePlaylistGuard,
            cancellationToken);
    }

    /// <summary>
    /// Stores the requested list on <paramref name="organisation"/> (an empty list is stored as none). A channel that was
    /// already held keeps its indexer-owned <c>youTubeChannelSearchForbidden</c>, and its
    /// <c>youTubePlaylistQueryIsExpensive</c> while its playlist is unchanged. Leaves the stored list alone when the PATCH
    /// does not send one.
    /// </summary>
    public static void Apply(NewsOrganisation organisation, NewsOrganisationChangeRequest change)
    {
        if (!ListRequested(change))
        {
            return;
        }

        organisation.AdditionalYouTubeChannels = AdditionalYouTubeChannelsCore.WithPreservedFlags(
            Projected(organisation, change),
            id => organisation.AdditionalYouTubeChannelFor(id));
    }
}
