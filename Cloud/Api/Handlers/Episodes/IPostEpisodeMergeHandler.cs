using Microsoft.Azure.Functions.Worker.Http;
using Api.Models;

namespace Api.Handlers.Episodes;

public interface IPostEpisodeMergeHandler
{
    Task<HttpResponseData> Handle(
        IHandlerContext ctx,
        EpisodeMergeCommand command,
        CancellationToken cancellationToken);
}
