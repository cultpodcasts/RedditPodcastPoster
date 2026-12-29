using Api.Dtos;
using Api.Models;
using Api.Services.News;
using Microsoft.Azure.Functions.Worker.Http;

namespace Api.Handlers.News;

/// <summary>
/// POST newsshow/preview. A query: 200 with the plan (also when the write would refuse it), 400 for an invalid body,
/// 500 when the reads failed.
/// </summary>
public class PostNewsShowCreatePreviewHandler(INewsShowCreatePreviewService previewService)
    : IPostNewsShowCreatePreviewHandler
{
    public async Task<HttpResponseData> Handle(
        IHandlerContext ctx,
        NewsShowCreateCommand command,
        CancellationToken cancellationToken)
    {
        if (NewsShowCreateChecks.Validate(command) is { } invalid)
        {
            return await ctx.BadRequest(ApiErrorResponse.Failure(invalid.Error!), cancellationToken);
        }

        var result = await previewService.PreviewAsync(command, cancellationToken);
        if (result.Status == NewsShowCreateStatus.Failed)
        {
            return await ctx.InternalError(
                ApiErrorResponse.Failure("Unable to preview the news show"), cancellationToken);
        }

        var accepted = result.Status == NewsShowCreateStatus.Accepted;
        return await ctx.Ok(
            new NewsShowCreatePreviewResponse
            {
                WouldBeAccepted = accepted,
                Name = result.Name,
                NewsOrganisationId = result.NewsOrganisationId,
                NewsOrganisationName = result.NewsOrganisationName,
                ExistingNewsShowId = accepted ? null : result.Id,
                Error = result.Error,
                Retryable = result.Status == NewsShowCreateStatus.RedirectCheckUnavailable ? true : null,
                RedirectKey = result.RedirectKey,
                RedirectTarget = result.RedirectTarget
            },
            cancellationToken);
    }
}
