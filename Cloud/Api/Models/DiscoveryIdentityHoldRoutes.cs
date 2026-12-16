namespace Api.Models;

/// <summary>Route + body of <c>POST DiscoveryCuration/holds/{holdId}/resolve</c> (#1703).</summary>
public sealed record DiscoveryIdentityHoldResolveRoute(Guid HoldId, Guid PodcastId);
