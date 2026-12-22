using Api.Models;
using Microsoft.Extensions.Logging;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;

namespace Api.Services.XPostOrder;

public class XPostOrderGetService(
    IXPostCuratorOrderStore store,
    ILogger<XPostOrderGetService> logger) : IXPostOrderGetService
{
    public async Task<XPostOrderGetResult> GetAsync(CancellationToken cancellationToken)
    {
        try
        {
            return new XPostOrderGetResult(XPostOrderGetStatus.Ok, await store.Get(cancellationToken));
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failure to get the X post curator order.");
            return new XPostOrderGetResult(XPostOrderGetStatus.Failed);
        }
    }
}
