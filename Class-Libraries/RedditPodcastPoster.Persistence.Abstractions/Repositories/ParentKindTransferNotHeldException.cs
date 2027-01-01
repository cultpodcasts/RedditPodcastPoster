namespace RedditPodcastPoster.Persistence.Abstractions.Repositories;

/// <summary>A transfer-only write was refused because the transfer lock and its running job are not both held.</summary>
public sealed class ParentKindTransferNotHeldException(Guid parentId, string reason)
    : InvalidOperationException($"Transfer write for id '{parentId}' refused: {reason}")
{
    public Guid ParentId { get; } = parentId;
}
