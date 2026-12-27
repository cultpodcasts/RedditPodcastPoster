using Microsoft.Azure.Functions.Worker.Http;
using Api.Models;

namespace Api.Handlers.Episodes;

public interface IPostEpisodePodcastMoveHandler
{
    Task<HttpResponseData> Handle(
        IHandlerContext ctx,
        EpisodePodcastMoveCommand command,
        CancellationToken cancellationToken);
}
