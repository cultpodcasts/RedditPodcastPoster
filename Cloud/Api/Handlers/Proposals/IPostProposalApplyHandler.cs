using Microsoft.Azure.Functions.Worker.Http;

namespace Api.Handlers.Proposals;

public interface IPostProposalApplyHandler
{
    Task<HttpResponseData> Handle(IHandlerContext ctx, Guid proposalId, CancellationToken c);
}
