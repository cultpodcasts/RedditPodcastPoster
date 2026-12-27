using System.Text.Json;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Extensions.Logging;
using Api.Models;
using Api.Services.Podcasts;

namespace Api.Functions;

/// <summary>
/// Background worker for <c>POST podcast/index/{name}/backlog</c> (#1668). Runs (or resumes after a redelivery) the
/// backlog-confirm job batch by batch and persists progress to <c>BacklogConfirmJobs</c> for the status query.
/// </summary>
public class PodcastBacklogConfirmQueueFunction(
    IPodcastBacklogConfirmProcessor processor,
    ILogger<PodcastBacklogConfirmQueueFunction> logger)
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    [Function("PodcastBacklogConfirmQueue")]
    public async Task Run(
        [QueueTrigger(PodcastBacklogConfirmQueueMessage.QueueName, Connection = "AzureWebJobsStorage")]
        string messageBody)
    {
        PodcastBacklogConfirmQueueMessage? message;
        try
        {
            message = JsonSerializer.Deserialize<PodcastBacklogConfirmQueueMessage>(messageBody, JsonOptions);
        }
        catch (JsonException ex)
        {
            logger.LogError(ex, "{method}: Invalid backlog-confirm queue payload.", nameof(Run));
            return;
        }

        if (message is null || message.PodcastId == Guid.Empty)
        {
            logger.LogError("{method}: Backlog-confirm queue payload missing podcastId.", nameof(Run));
            return;
        }

        logger.LogInformation(
            "{method}: Starting queued backlog confirm for podcast '{podcastId}'.", nameof(Run), message.PodcastId);
        await processor.ProcessAsync(message, CancellationToken.None);
    }
}
