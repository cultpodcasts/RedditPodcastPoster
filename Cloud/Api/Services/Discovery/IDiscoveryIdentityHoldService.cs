using RedditPodcastPoster.Models.Discovery;

namespace Api.Services.Discovery;

public enum DiscoveryIdentityHoldCommandStatus
{
    /// <summary>Done, or already done (a repeat of the same command is accepted, not re-applied).</summary>
    Accepted,
    NotFound,

    /// <summary>The chosen podcast is not one of the hold's candidates.</summary>
    BadRequest,

    /// <summary>The hold is already closed the other way (dismissed vs resolved, or resolved to another podcast), or its report is not processed.</summary>
    Conflict,

    /// <summary>The re-submit failed; the hold stays open so the curator can retry.</summary>
    Failed
}

public sealed record DiscoveryIdentityHoldCommandResult(DiscoveryIdentityHoldCommandStatus Status, string? Error = null);

/// <summary>Queries and commands over discovery identity holds (#1703). Queries change nothing; commands return an outcome, never the hold.</summary>
public interface IDiscoveryIdentityHoldService
{
    /// <summary>Query: every open hold, oldest first. The count is the list length.</summary>
    Task<IReadOnlyList<DiscoveryIdentityHold>> ListOpenAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Command: re-submits the held result with <paramref name="podcastId"/> (one of the hold's candidates), then closes
    /// the hold <c>Resolved</c>. Only closes after a successful ingest. Idempotent: a second resolve to the same podcast
    /// is accepted without ingesting again.
    /// </summary>
    Task<DiscoveryIdentityHoldCommandResult> ResolveAsync(Guid holdId, Guid podcastId, CancellationToken cancellationToken);

    /// <summary>Command: closes an open hold <c>Dismissed</c> without ingesting. Idempotent.</summary>
    Task<DiscoveryIdentityHoldCommandResult> DismissAsync(Guid holdId, CancellationToken cancellationToken);
}
