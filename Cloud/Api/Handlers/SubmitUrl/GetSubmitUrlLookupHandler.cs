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
    private const string SuperviseScope = "supervise";

    public async Task<HttpResponseData> Handle(
        IHandlerContext ctx,
        Uri url,
        CancellationToken cancellationToken)
    {
        var body = await submitUrlLookupService.LookupAsync(url, cancellationToken);
        // Same read-any rule as GET staged (StagedSubmissionsController.CanReadAny, #1848): curate or supervise, never curate:supervised.
        var caller = new SubmitUrlLookupCaller(
            ctx.Subject,
            !ctx.HasScope(SupervisedCuratorScope) && (ctx.HasScope(CuratorScope) || ctx.HasScope(SuperviseScope)));
        var annotations = await annotator.Annotate(url, body, caller, cancellationToken);
        return await ctx.Ok(body.ToDto(annotations), cancellationToken);
    }
}
