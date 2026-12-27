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

public enum XPostQueueGetStatus
{
    Ok,
    Failed
}

/// <summary>One item of the X posting queue in default order; <paramref name="Kind"/> is a ContentKind name.</summary>
public record XPostQueueEntry(
    Guid Id,
    string Kind,
    string Title,
    string ParentName,
    DateTime ReleaseUtc,
    bool Hero,
    bool FitsBudget);

public record XPostQueueGetResult(XPostQueueGetStatus Status, IReadOnlyList<XPostQueueEntry>? Items = null);

/// <summary>An ordered reference in a <c>PUT x-post-order</c> command (kind is a ContentKind name).</summary>
public record XPostOrderItemRef(Guid Id, string Kind);
