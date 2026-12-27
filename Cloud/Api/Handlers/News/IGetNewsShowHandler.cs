using Microsoft.Azure.Functions.Worker.Http;

namespace Api.Handlers.News;

public interface IGetNewsShowHandler
{
    Task<HttpResponseData> Handle(IHandlerContext ctx, string identifier, CancellationToken c);
}
