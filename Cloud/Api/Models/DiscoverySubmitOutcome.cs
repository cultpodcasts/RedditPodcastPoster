using RedditPodcastPoster.Catalogue.Authority;
using RedditPodcastPoster.UrlSubmission.Categorisation;
using RedditPodcastPoster.EntitySearchIndexer.Models;
using RedditPodcastPoster.UrlSubmission.Languages;

namespace Api.Models;

/// <param name="EpisodeId">The podcast episode, or the news report / TV episode when <paramref name="ContentKind"/> is set.</param>
/// <param name="PodcastId">The podcast, or the news organisation / TV show when <paramref name="ContentKind"/> is set.</param>
/// <param name="ContentKind"><c>NewsReport</c> or <c>TvShowEpisode</c>; null for a podcast episode.</param>
/// <param name="StagedSubmissionId">The staged submission when the item was staged instead of ingested (message <c>Staged</c>).</param>
public record DiscoverySubmitItemOutcome(
    Guid DiscoveryItemId,
    Guid? EpisodeId,
    Guid? PodcastId,
    string Message,
    string? Error = null,
    string? ContentKind = null,
    Guid? StagedSubmissionId = null);

public record DiscoverySubmitOutcome(
    string Message,
    bool ErrorsOccurred,
    IReadOnlyList<DiscoverySubmitItemOutcome> Results,
    EntitySearchIndexerResponse SearchIndexer,
    IReadOnlyList<CatalogueLanguageHold>? LanguageDecisionsRequired = null,
    IReadOnlyList<CatalogueIdentityHold>? IdentityDecisionsRequired = null,
    IReadOnlyList<DiscoveryKindHold>? KindDecisionsRequired = null,
    string? Conflict = null);

/// <summary>
/// <see cref="DiscoverySubmitOutcome.Conflict"/> values: why an outcome is a 409. Tells the outcome 409 apart from the
/// unavailable-reports 409 (<c>{ message, documentIds }</c>), which never carries the property (#1920).
/// </summary>
public static class DiscoverySubmitConflicts
{
    /// <summary>A selected film already holds a different link for that service (#1909).</summary>
    public const string KindTargetConflict = "KindTargetConflict";
}

public static class DiscoverySubmitItemOutcomeMessages
{
    /// <summary><see cref="DiscoverySubmitItemOutcome.Message"/> for an item whose submit threw.</summary>
    public const string Error = "Error";

    /// <summary><see cref="DiscoverySubmitItemOutcome.Message"/> for an item that was staged instead of ingested.</summary>
    public const string Staged = "Staged";

    /// <summary>
    /// <see cref="DiscoverySubmitItemOutcome.Message"/> for an item held for a curator's podcast choice (#1703): the
    /// video's channel is shared by several podcasts and none of their playlists contain it. Not an error: a hold was
    /// recorded and <c>GET DiscoveryCuration/holds</c> lists it.
    /// </summary>
    public const string IdentityHoldOpen = "IdentityHoldOpen";

    /// <summary>A supervised pick whose link is already on a staged item (#2253); its id is returned.</summary>
    public const string AlreadyStaged = "AlreadyStaged";

    /// <summary>
    /// A supervised pick that was not staged and changed nothing (#2253): the card stays open, marked for a curator.
    /// </summary>
    public const string NeedsCurator = "NeedsCurator";
}
