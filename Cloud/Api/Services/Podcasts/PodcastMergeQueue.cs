using System.Text.Json;
using Api.Models;
using Azure.Storage.Queues;

namespace Api.Services.Podcasts;

public interface IPodcastMergeQueue
{
    Task EnqueueAsync(PodcastMergeQueueMessage message, CancellationToken cancellationToken);
}

/// <summary>The client is lazy so that hosts without queue settings can still be composed.</summary>
public sealed class PodcastMergeQueue(Lazy<QueueClient> queueClient) : IPodcastMergeQueue
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public async Task EnqueueAsync(PodcastMergeQueueMessage message, CancellationToken cancellationToken)
    {
        await queueClient.Value.CreateIfNotExistsAsync(cancellationToken: cancellationToken);
        await queueClient.Value.SendMessageAsync(
            JsonSerializer.Serialize(message, JsonOptions), cancellationToken);
    }
}
