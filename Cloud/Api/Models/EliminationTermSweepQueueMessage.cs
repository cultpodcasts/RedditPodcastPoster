using System.Text.Json.Serialization;

namespace Api.Models;

/// <summary>Storage Queue message that applies an added elimination term to stored items (RPP #2072).</summary>
public sealed class EliminationTermSweepQueueMessage
{
    public const string QueueName = "elimination-term-sweep";

    [JsonPropertyName("term")]
    public string? Term { get; init; }
}
