namespace Api.Models;

public enum DiscoveryCurationSubmitStatus
{
    Ok,
    Failed,

    /// <summary>A requested report is held for supervisor review (or otherwise not curatable).</summary>
    Conflict,

    /// <summary>At least one item's language is not supported yet; nothing was claimed or created.</summary>
    LanguageDecisionRequired,

    /// <summary>At least one unmapped item has a suggest-only kind hint; nothing was claimed or created.</summary>
    KindDecisionRequired,

    /// <summary>A select arrived with a missing or unrecognised kind key; nothing was claimed or created.</summary>
    InvalidKindDecision,

    /// <summary>
    /// A select named an existing film that already holds a different Spotify / Apple link than the item's (#1909, as
    /// Move to film #1522). HTTP 409; nothing was claimed or written. The outcome's item errors carry the conflicting link.
    /// </summary>
    KindTargetConflict,

    /// <summary>At least one item's authority search is ambiguous; nothing was claimed or created.</summary>
    IdentityDecisionRequired,

    /// <summary>A supervised stage request is refused (#2253); <c>Message</c> says why. Nothing was claimed.</summary>
    InvalidRequest
}

public record DiscoveryCurationSubmitResult(
    DiscoveryCurationSubmitStatus Status,
    DiscoverySubmitOutcome? Outcome = null,
    IReadOnlyList<Guid>? UnavailableDocumentIds = null,
    string? Message = null,
    IReadOnlyList<Guid>? UnknownResultIds = null);
