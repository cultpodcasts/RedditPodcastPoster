using System.Text.Json;
using Api.Models;
using Api.Services.Podcasts;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Extensions.Logging;

namespace Api.Functions;

/// <summary>Background worker for <c>POST podcast/{targetId}/merge</c> (#1921).</summary>
public class PodcastMergeQueueFunction(
    IPodcastMergeJobRunner runner,
    ILogger<PodcastMergeQueueFunction> logger)
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    [Function("PodcastMergeQueue")]
    public async Task Run(
        [QueueTrigger(PodcastMergeQueueMessage.QueueName, Connection = "AzureWebJobsStorage")]
        string messageBody)
    {
        PodcastMergeQueueMessage? message;
        try
        {
            message = JsonSerializer.Deserialize<PodcastMergeQueueMessage>(messageBody, JsonOptions);
        }
        catch (JsonException ex)
        {
            logger.LogError(ex, "Invalid podcast-merge queue payload.");
            return;
        }

        if (message is null || message.MergeId == Guid.Empty)
        {
            logger.LogError("Podcast-merge queue payload is missing mergeId.");
            return;
        }

        await runner.RunAsync(message.MergeId, CancellationToken.None);
    }
}
