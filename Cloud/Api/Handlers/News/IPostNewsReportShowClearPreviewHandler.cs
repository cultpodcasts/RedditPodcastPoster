using Api.Models;
using Microsoft.Azure.Functions.Worker.Http;

namespace Api.Handlers.News;

public interface IPostNewsReportShowClearPreviewHandler
{
    Task<HttpResponseData> Handle(
        IHandlerContext ctx,
        NewsReportNewsShowMoveCommand command,
        CancellationToken cancellationToken);
}
