using RedditPodcastPoster.Models.Services;
using RedditPodcastPoster.Models.YouTube;

namespace RedditPodcastPoster.Models.Catalogue;

/// <summary>
/// Consumable catalogue playable (Episode, TvShowEpisode, Film, NewsReport).
/// Film satisfies Description / Language / SearchTerms via <see cref="Publisher"/>
/// and HashTag via <see cref="IPromotable"/> / <see cref="Publisher.HashTag"/>.
/// Parent-denormalised <c>PublisherSearchTerms</c> / <c>PublisherLanguage</c> live on
/// <see cref="Playable"/> only (not Film).
/// </summary>
public interface IPlayable
{
    bool IsRemoved();

    /// <summary>The history of changes (#1937). Never published. See <see cref="AuditRecord"/>.</summary>
    List<AuditRecord>? AuditLog { get; set; }

    /// <summary>Set by <see cref="PlayableAuditCarry"/> on a move; never stored.</summary>
    AuditCarry? MovedFrom { get; }

    void SetMovedFrom(AuditCarry? carry);

    /// <summary>UTC creation stamp (#1929); null on rows created before it existed. See <see cref="CatalogueCreated"/>.</summary>
    DateTime? Created { get; set; }

    /// <summary>Semantic release (year / date / UTC datetime). Prefer <see cref="SetRelease"/>.</summary>
    CatalogueRelease? Release { get; set; }

    /// <summary>UTC sort key for Cosmos range filters and ordering; maintained from <see cref="Release"/>.</summary>
    DateTime ReleaseSort { get; }

    string Description { get; set; }

    TimeSpan Length { get; set; }

    bool Explicit { get; set; }

    string? Language { get; set; }

    string? SearchTerms { get; set; }

    List<string> Subjects { get; set; }

    List<string> RemovedSubjects { get; set; }

    List<PlayableSubjectMatch> Matches { get; set; }

    string[]? Guests { get; set; }

    Dictionary<string, ServiceLink>? Services { get; set; }

    /// <summary>
    /// Extra YouTube uploads of this item (RPP #1411), in display order. The primary upload stays on
    /// <c>services.youtube</c>. Omitted when there are none.
    /// </summary>
    List<YouTubeAlternate>? AdditionalYouTube { get; set; }

    /// <summary>Sets <see cref="Release"/> and syncs <see cref="ReleaseSort"/>.</summary>
    void SetRelease(CatalogueRelease? release);
}
