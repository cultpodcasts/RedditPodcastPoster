using System.Text.Json;
using Api.Models;
using Azure.Storage.Queues;

namespace Api.Services.EliminationTerms;

/// <remarks>The queue client is created on first use, so a host composes without storage settings.</remarks>
public sealed class EliminationTermSweepQueue(Lazy<QueueClient> queueClient) : IEliminationTermSweepQueue
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public async Task EnqueueAsync(EliminationTermSweepQueueMessage message, CancellationToken cancellationToken)
    {
        await queueClient.Value.CreateIfNotExistsAsync(cancellationToken: cancellationToken);
        await queueClient.Value.SendMessageAsync(
            JsonSerializer.Serialize(message, JsonOptions), cancellationToken);
    }
}
