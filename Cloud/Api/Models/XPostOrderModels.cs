using RedditPodcastPoster.Models.Social;

namespace Api.Models;

public enum XPostOrderGetStatus
{
    Ok,
    Failed
}

public record XPostOrderGetResult(XPostOrderGetStatus Status, XPostCuratorOrder? Order = null);

public enum XPostOrderUpdateStatus
{
    Ok,
    BadRequest,
    Failed
}

public record XPostOrderUpdateResult(XPostOrderUpdateStatus Status, string? Error = null);

/// <summary>An ordered reference in a <c>PUT x-post-order</c> command (kind is a ContentKind name).</summary>
public record XPostOrderItemRef(Guid Id, string Kind);
