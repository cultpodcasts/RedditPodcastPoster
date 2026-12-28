using System.Net;
using Api.Dtos;
using Api.Models;
using Api.Services.EliminationTerms;
using Microsoft.Azure.Functions.Worker.Http;
using Microsoft.Extensions.Logging;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;

namespace Api.Handlers.EliminationTerms;

/// <summary>Query: returns the term list, changes nothing.</summary>
public interface IGetEliminationTermsHandler
{
    Task<HttpResponseData> Handle(IHandlerContext ctx, CancellationToken c);
}

/// <summary>Command: adds a term (idempotent), acknowledges with an empty 202.</summary>
public interface IPostEliminationTermHandler
{
    Task<HttpResponseData> Handle(IHandlerContext ctx, AddEliminationTermRequest body, CancellationToken c);
}

/// <summary>Command: removes a term (a missing term is a no-op), acknowledges with an empty 202.</summary>
public interface IDeleteEliminationTermHandler
{
    Task<HttpResponseData> Handle(IHandlerContext ctx, string term, CancellationToken c);
}

public class GetEliminationTermsHandler(
    IEliminationTermsRepository repository) : IGetEliminationTermsHandler
{
    public async Task<HttpResponseData> Handle(IHandlerContext ctx, CancellationToken c)
    {
        var stored = await repository.Get();
        var terms = EliminationTermsRules.NormaliseList(stored?.Terms ?? []);
        return await ctx.Ok(new EliminationTermsResponse { Terms = terms.ToArray() }, c);
    }
}

/// <summary>Query: what a retroactive add of the term would remove (#2120), changes nothing.</summary>
public interface IGetEliminationTermMatchesHandler
{
    Task<HttpResponseData> Handle(IHandlerContext ctx, string term, CancellationToken c);
}

public class GetEliminationTermMatchesHandler(IEliminationTermSweep sweep) : IGetEliminationTermMatchesHandler
{
    public async Task<HttpResponseData> Handle(IHandlerContext ctx, string term, CancellationToken c)
    {
        var invalid = EliminationTermsRules.ValidateForAdd(term);
        if (invalid is not null)
        {
            return await ctx.BadRequest(ApiErrorResponse.Failure(invalid), c);
        }

        var normalised = EliminationTermsRules.Normalise(term);
        var counts = await sweep.Count(normalised, c);
        return await ctx.Ok(new EliminationTermMatchesResponse
        {
            Term = normalised,
            Episodes = counts.Episodes,
            TvShowEpisodes = counts.TvShowEpisodes,
            NewsReports = counts.NewsReports
        }, c);
    }
}

public class PostEliminationTermHandler(
    IEliminationTermsRepository repository,
    IEliminationTermSweepQueue sweepQueue,
    ILogger<PostEliminationTermHandler> logger) : IPostEliminationTermHandler
{
    public async Task<HttpResponseData> Handle(IHandlerContext ctx, AddEliminationTermRequest body, CancellationToken c)
    {
        var invalid = EliminationTermsRules.ValidateForAdd(body.Term);
        if (invalid is not null)
        {
            return await ctx.BadRequest(ApiErrorResponse.Failure(invalid), c);
        }

        var term = EliminationTermsRules.Normalise(body.Term);
        var result = await repository.Change(stored => EliminationTermsRules.Add(stored, term), c);
        if (body.ApplyRetroactively == true &&
            result.Status is EliminationTermsChangeStatus.Committed or EliminationTermsChangeStatus.Unchanged)
        {
            try
            {
                await sweepQueue.EnqueueAsync(new EliminationTermSweepQueueMessage { Term = term }, c);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError(ex, "Elimination term '{eliminationTerm}' saved but its sweep was not queued.", term);
                return await ctx.Json(
                    HttpStatusCode.ServiceUnavailable,
                    ApiErrorResponse.Failure(
                        "The term was saved, but applying it to stored episodes could not be started; send it again."),
                    c);
            }
        }

        return await ToResponse(ctx, result, c);
    }

    internal static async Task<HttpResponseData> ToResponse(
        IHandlerContext ctx, EliminationTermsChangeResult result, CancellationToken c) =>
        result.Status switch
        {
            EliminationTermsChangeStatus.Committed or EliminationTermsChangeStatus.Unchanged => ctx.Accepted(),
            EliminationTermsChangeStatus.Rejected =>
                await ctx.BadRequest(ApiErrorResponse.Failure(result.Rejection ?? "Bad request"), c),
            _ => await ctx.Conflict(
                ApiErrorResponse.Failure("The elimination terms were changed concurrently; retry."), c)
        };
}

public class DeleteEliminationTermHandler(
    IEliminationTermsRepository repository) : IDeleteEliminationTermHandler
{
    public async Task<HttpResponseData> Handle(IHandlerContext ctx, string term, CancellationToken c)
    {
        var invalid = EliminationTermsRules.ValidateForRemove(term);
        if (invalid is not null)
        {
            return await ctx.BadRequest(ApiErrorResponse.Failure(invalid), c);
        }

        var result = await repository.Change(stored => EliminationTermsRules.Remove(stored, term), c);
        return await PostEliminationTermHandler.ToResponse(ctx, result, c);
    }
}
