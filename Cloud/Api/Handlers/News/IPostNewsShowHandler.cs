using Api.Models;
using Microsoft.Azure.Functions.Worker.Http;

namespace Api.Handlers.News;

public interface IPostNewsShowHandler
{
    Task<HttpResponseData> Handle(IHandlerContext ctx, NewsShowChangeRequestWrapper request, CancellationToken c);
}
