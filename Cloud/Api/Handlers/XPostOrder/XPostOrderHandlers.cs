using Api.Dtos;
using Api.Dtos.Mapping;
using Api.Models;
using Api.Services.XPostOrder;
using Microsoft.Azure.Functions.Worker.Http;
using Microsoft.Extensions.Logging;

namespace Api.Handlers.XPostOrder;

public interface IGetXPostOrderHandler
{
    Task<HttpResponseData> Handle(IHandlerContext ctx, CancellationToken c);
}

public interface IPutXPostOrderHandler
{
    Task<HttpResponseData> Handle(IHandlerContext ctx, XPostOrderUpdateRequest body, CancellationToken c);
}

/// <summary>Query: returns the stored order (empty when none) and changes nothing.</summary>
public class GetXPostOrderHandler(
    IXPostOrderGetService getService,
    ILogger<GetXPostOrderHandler> logger) : IGetXPostOrderHandler
{
    public async Task<HttpResponseData> Handle(IHandlerContext ctx, CancellationToken c)
    {
        var result = await getService.GetAsync(c);
        if (result.Status != XPostOrderGetStatus.Ok)
        {
            logger.LogError("X post order get failed.");
            return ctx.InternalError();
        }

        var items = (result.Order?.Items ?? [])
            .Where(x => x != null && x.Id != Guid.Empty && Enum.TryParse<ContentKindDto>(x.Kind, out _))
            .OrderBy(x => x.Rank)
            .Select(x => new XPostOrderItemDto
            {
                Id = x.Id,
                Kind = Enum.Parse<ContentKindDto>(x.Kind),
                Rank = x.Rank
            })
            .ToArray();
        return await ctx.Ok(
            new Dtos.XPostOrderResponse
            {
                Items = items,
                UpdatedUtc = result.Order == null
                    ? null
                    : new DateTimeOffset(DateTime.SpecifyKind(result.Order.UpdatedUtc, DateTimeKind.Utc))
            },
            c);
    }
}

/// <summary>Command: validates and stores the order and answers an empty 202.</summary>
public class PutXPostOrderHandler(
    IXPostOrderUpdateService updateService,
    ILogger<PutXPostOrderHandler> logger) : IPutXPostOrderHandler
{
    public async Task<HttpResponseData> Handle(IHandlerContext ctx, XPostOrderUpdateRequest body, CancellationToken c)
    {
        var result = await updateService.UpdateAsync(
            (body.Items ?? []).Select(x => new XPostOrderItemRef(x.Id, x.Kind.ToString())).ToArray(), c);
        return result.Status switch
        {
            XPostOrderUpdateStatus.Ok => ctx.Accepted(),
            XPostOrderUpdateStatus.BadRequest =>
                await ctx.BadRequest(ApiErrorResponse.Failure(result.Error ?? "Bad request"), c),
            XPostOrderUpdateStatus.Failed => ctx.InternalError(),
            _ => LogAndFail(ctx)
        };
    }

    private HttpResponseData LogAndFail(IHandlerContext ctx)
    {
        logger.LogError("X post order update failed with unexpected status.");
        return ctx.InternalError();
    }
}
