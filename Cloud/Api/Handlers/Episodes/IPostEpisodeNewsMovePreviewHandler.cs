using Api.Models;
using Microsoft.Azure.Functions.Worker.Http;

namespace Api.Handlers.Episodes;

public interface IPostEpisodeNewsMovePreviewHandler
{
    Task<HttpResponseData> Handle(IHandlerContext ctx, EpisodeNewsMoveCommand command, CancellationToken cancellationToken);
}
