using Microsoft.Azure.Functions.Worker.Http;

namespace Api.Handlers.News;

public interface IGetNewsOrganisationShowsHandler
{
    Task<HttpResponseData> Handle(IHandlerContext ctx, Guid newsOrganisationId, CancellationToken c);
}
