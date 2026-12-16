using System.Text.Json;
using Azure.Storage.Queues;
using Microsoft.Extensions.Logging;
using Api.Models;

namespace Api.Services.Podcasts;

public sealed class PodcastBacklogConfirmQueue(
    QueueClient queueClient,
    ILogger<PodcastBacklogConfirmQueue> logger) : IPodcastBacklogConfirmQueue
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public async Task EnqueueAsync(PodcastBacklogConfirmQueueMessage message, CancellationToken cancellationToken)
    {
        await queueClient.CreateIfNotExistsAsync(cancellationToken: cancellationToken);
        var payload = JsonSerializer.Serialize(message, JsonOptions);
        await queueClient.SendMessageAsync(payload, cancellationToken);
        logger.LogInformation(
            "{method}: Enqueued backlog confirm for podcast '{podcastId}'.",
            nameof(EnqueueAsync),
            message.PodcastId);
    }
}
