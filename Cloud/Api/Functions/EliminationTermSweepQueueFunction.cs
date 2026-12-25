using System.Text.Json;
using Api.Models;
using Api.Services.EliminationTerms;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Extensions.Logging;

namespace Api.Functions;

/// <summary>
/// Background worker for <c>POST elimination-terms</c> with <c>applyRetroactively</c> (RPP #2072). A sweep reads every
/// stored episode, so it does not run inside the request. A failure is retried by the queue.
/// </summary>
public class EliminationTermSweepQueueFunction(
    IEliminationTermSweep sweep,
    ILogger<EliminationTermSweepQueueFunction> logger)
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    [Function("EliminationTermSweepQueue")]
    public async Task Run(
        [QueueTrigger(EliminationTermSweepQueueMessage.QueueName, Connection = "AzureWebJobsStorage")]
        string messageBody)
    {
        EliminationTermSweepQueueMessage? message;
        try
        {
            message = JsonSerializer.Deserialize<EliminationTermSweepQueueMessage>(messageBody, JsonOptions);
        }
        catch (JsonException ex)
        {
            logger.LogError(ex, "{method}: Invalid elimination-term sweep payload.", nameof(Run));
            return;
        }

        if (string.IsNullOrWhiteSpace(message?.Term))
        {
            logger.LogError("{method}: Elimination-term sweep payload has no term.", nameof(Run));
            return;
        }

        await sweep.Sweep(message.Term, CancellationToken.None);
    }
}
