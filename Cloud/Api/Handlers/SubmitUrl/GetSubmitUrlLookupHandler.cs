using Microsoft.Azure.Functions.Worker.Http;
using Api.Dtos.Extensions;
using Api.Services.SubmitUrl;

namespace Api.Handlers.SubmitUrl;

public class GetSubmitUrlLookupHandler(
    ISubmitUrlLookupService submitUrlLookupService,
    ISubmitUrlLookupAnnotator annotator)
    : IGetSubmitUrlLookupHandler
{
    private const string CuratorScope = "curate";
    private const string SupervisedCuratorScope = "curate:supervised";

    public async Task<HttpResponseData> Handle(
        IHandlerContext ctx,
        Uri url,
        CancellationToken cancellationToken)
    {
        var body = await submitUrlLookupService.LookupAsync(url, cancellationToken);
        // Same curator rule as the staged routes (StagedSubmissionsController): curate or curate:supervised.
        var caller = new SubmitUrlLookupCaller(
            ctx.Subject,
            ctx.HasScope(CuratorScope) || ctx.HasScope(SupervisedCuratorScope));
        var annotations = await annotator.Annotate(url, body, caller, cancellationToken);
        return await ctx.Ok(body.ToDto(annotations), cancellationToken);
    }
}
