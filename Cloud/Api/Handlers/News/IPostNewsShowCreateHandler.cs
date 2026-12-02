using Api.Models;
using Microsoft.Azure.Functions.Worker.Http;

namespace Api.Handlers.News;

public interface IPostNewsShowCreateHandler
{
    Task<HttpResponseData> Handle(IHandlerContext ctx, NewsShowCreateCommand request, CancellationToken c);
}
