using Microsoft.Azure.Functions.Worker.Http;
using Api.Models;

namespace Api.Handlers.Episodes;

public interface IPostEpisodeAttachRestoreHandler
{
    Task<HttpResponseData> Handle(
        IHandlerContext ctx,
        EpisodeAttachRestoreCommand command,
        CancellationToken cancellationToken);
}
