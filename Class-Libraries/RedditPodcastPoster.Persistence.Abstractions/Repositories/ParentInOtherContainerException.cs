namespace RedditPodcastPoster.Persistence.Abstractions.Repositories;

/// <summary>
/// A podcast or news podcast save was refused because its id is held by the other kind's container (ADR 0008: one
/// id, one container, except during a transfer).
/// </summary>
public sealed class ParentInOtherContainerException(Guid parentId, string otherContainer)
    : InvalidOperationException(
        $"Id '{parentId}' is already held by the {otherContainer} container; one id is never in both.")
{
    public Guid ParentId { get; } = parentId;
}
