using Api.Models;
using Microsoft.Azure.Functions.Worker.Http;

namespace Api.Handlers.News;

public interface IPostNewsShowCreatePreviewHandler
{
    Task<HttpResponseData> Handle(IHandlerContext ctx, NewsShowCreateCommand command, CancellationToken cancellationToken);
}
