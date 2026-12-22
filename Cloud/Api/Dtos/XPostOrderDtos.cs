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
