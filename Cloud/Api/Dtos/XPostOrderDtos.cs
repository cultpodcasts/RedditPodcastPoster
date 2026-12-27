using System.Text.Json.Serialization;
using Api.Contracts;

namespace Api.Dtos;

/// <summary>One ordered reference in the curator's X posting order: the episode id, its kind and zero-based rank.</summary>
[ExportContract]
public sealed class XPostOrderItemDto
{
    [JsonPropertyName("id")]
    [JsonPropertyOrder(10)]
    public required Guid Id { get; init; }

    [JsonPropertyName("kind")]
    [JsonPropertyOrder(11)]
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public required ContentKindDto Kind { get; init; }

    [JsonPropertyName("rank")]
    [JsonPropertyOrder(12)]
    public required int Rank { get; init; }
}

/// <summary>
/// Read model of <c>GET x-post-order</c> (#1990): the stored order, or an empty list when none has been written.
/// Entries may be stale (item posted, removed or aged out); the posting run ignores those.
/// </summary>
[ExportContract]
public sealed class XPostOrderResponse
{
    [JsonPropertyName("items")]
    [JsonPropertyOrder(10)]
    public required IReadOnlyList<XPostOrderItemDto> Items { get; init; }

    /// <summary>When the order was last written (UTC); null when none has been written.</summary>
    [JsonPropertyName("updatedUtc")]
    [JsonPropertyOrder(11)]
    public DateTimeOffset? UpdatedUtc { get; init; }
}

/// <summary>One reference in the <c>PUT x-post-order</c> body; its position in the list is its rank.</summary>
[ExportContract]
public sealed class XPostOrderItemRequest
{
    [JsonPropertyName("id")]
    [JsonPropertyOrder(10)]
    public required Guid Id { get; init; }

    [JsonPropertyName("kind")]
    [JsonPropertyOrder(11)]
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public required ContentKindDto Kind { get; init; }
}

/// <summary>Command body of <c>PUT x-post-order</c>: the complete ordered list, first item posts first.</summary>
[ExportContract]
public sealed class XPostOrderUpdateRequest
{
    [JsonPropertyName("items")]
    [JsonPropertyOrder(10)]
    public required List<XPostOrderItemRequest> Items { get; init; }
}

/// <summary>Why an item sits where it does in the default X posting queue.</summary>
[ExportContract]
public enum XPostQueueReasonDto
{
    /// <summary>On the hero list, so it ranks ahead of every other item.</summary>
    Hero,

    /// <summary>Ranked by release time, newest first.</summary>
    Release
}

/// <summary>One item of the X posting queue, in default order.</summary>
[ExportContract]
public sealed class XPostQueueItemDto
{
    [JsonPropertyName("id")]
    [JsonPropertyOrder(10)]
    public required Guid Id { get; init; }

    [JsonPropertyName("kind")]
    [JsonPropertyOrder(11)]
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public required ContentKindDto Kind { get; init; }

    [JsonPropertyName("title")]
    [JsonPropertyOrder(12)]
    public required string Title { get; init; }

    /// <summary>The podcast, TV show, news organisation or news show; a film's own name for a film.</summary>
    [JsonPropertyName("parentName")]
    [JsonPropertyOrder(13)]
    public required string ParentName { get; init; }

    [JsonPropertyName("release")]
    [JsonPropertyOrder(14)]
    public required DateTimeOffset Release { get; init; }

    [JsonPropertyName("reason")]
    [JsonPropertyOrder(15)]
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public required XPostQueueReasonDto Reason { get; init; }

    /// <summary>Whether the item fits what is left of today's X budget, posting in this order.</summary>
    [JsonPropertyName("fitsTodaysBudget")]
    [JsonPropertyOrder(16)]
    public required bool FitsTodaysBudget { get; init; }
}

/// <summary>
/// Read model of <c>GET x-post-queue</c> (#2034): what is eligible for an X post now, in default order (the saved
/// curator order is read separately from <c>GET x-post-order</c>).
/// </summary>
[ExportContract]
public sealed class XPostQueueResponse
{
    [JsonPropertyName("items")]
    [JsonPropertyOrder(10)]
    public required IReadOnlyList<XPostQueueItemDto> Items { get; init; }
}
