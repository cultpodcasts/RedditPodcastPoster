using Api.Models;
using Microsoft.Azure.Functions.Worker.Http;

namespace Api.Handlers.News;

public interface IPostNewsReportNewsShowMoveHandler
{
    Task<HttpResponseData> Handle(
        IHandlerContext ctx,
        NewsReportNewsShowMoveCommand command,
        CancellationToken cancellationToken);
}
