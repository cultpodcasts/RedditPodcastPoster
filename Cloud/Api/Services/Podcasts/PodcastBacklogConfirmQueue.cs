using System.Text.Json;
using Azure.Storage.Queues;
using Microsoft.Extensions.Logging;
using Api.Models;

namespace Api.Services.Podcasts;

/// <remarks>The queue client is created on first use, so a host composes (and entry points resolve) without storage settings.</remarks>
public sealed class PodcastBacklogConfirmQueue(
    Lazy<QueueClient> queueClient,
    ILogger<PodcastBacklogConfirmQueue> logger) : IPodcastBacklogConfirmQueue
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public async Task EnqueueAsync(PodcastBacklogConfirmQueueMessage message, CancellationToken cancellationToken)
    {
        await queueClient.Value.CreateIfNotExistsAsync(cancellationToken: cancellationToken);
        var payload = JsonSerializer.Serialize(message, JsonOptions);
        await queueClient.Value.SendMessageAsync(payload, cancellationToken);
        logger.LogInformation(
            "{method}: Enqueued backlog confirm for podcast '{podcastId}'.",
            nameof(EnqueueAsync),
            message.PodcastId);
    }
}
