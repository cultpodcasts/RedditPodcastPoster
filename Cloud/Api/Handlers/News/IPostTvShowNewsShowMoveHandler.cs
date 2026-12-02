using Api.Models;
using Microsoft.Azure.Functions.Worker.Http;

namespace Api.Handlers.News;

public interface IPostTvShowNewsShowMoveHandler
{
    Task<HttpResponseData> Handle(
        IHandlerContext ctx,
        TvShowNewsShowMoveCommand command,
        CancellationToken cancellationToken);
}
