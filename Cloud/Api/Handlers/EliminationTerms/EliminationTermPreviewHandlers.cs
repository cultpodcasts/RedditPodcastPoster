using Api.Dtos;
using Api.Models;
using Api.Services.EliminationTerms;
using Microsoft.Azure.Functions.Worker.Http;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;

namespace Api.Handlers.EliminationTerms;

/// <summary>Query: what <c>POST elimination-terms</c> would do with the same body. Changes nothing.</summary>
public interface IPostEliminationTermPreviewHandler
{
    Task<HttpResponseData> Handle(IHandlerContext ctx, AddEliminationTermRequest body, CancellationToken c);
}

/// <summary>Query: what <c>DELETE elimination-terms/{term}</c> would do. Changes nothing.</summary>
public interface IPostEliminationTermDeletePreviewHandler
{
    Task<HttpResponseData> Handle(IHandlerContext ctx, string term, CancellationToken c);
}

public class PostEliminationTermPreviewHandler(IEliminationTermsRepository repository)
    : IPostEliminationTermPreviewHandler
{
    public async Task<HttpResponseData> Handle(IHandlerContext ctx, AddEliminationTermRequest body, CancellationToken c)
    {
        if (EliminationTermsRules.ValidateForAdd(body?.Term) is { } invalid)
        {
            return await ctx.BadRequest(ApiErrorResponse.Failure(invalid), c);
        }

        var term = EliminationTermsRules.Normalise(body!.Term);
        return await EliminationTermPreview.Respond(
            ctx, repository, term, stored => EliminationTermsRules.Add(stored, term), c);
    }
}

public class PostEliminationTermDeletePreviewHandler(IEliminationTermsRepository repository)
    : IPostEliminationTermDeletePreviewHandler
{
    public async Task<HttpResponseData> Handle(IHandlerContext ctx, string term, CancellationToken c)
    {
        if (EliminationTermsRules.ValidateForRemove(term) is { } invalid)
        {
            return await ctx.BadRequest(ApiErrorResponse.Failure(invalid), c);
        }

        return await EliminationTermPreview.Respond(
            ctx, repository, EliminationTermsRules.Normalise(term),
            stored => EliminationTermsRules.Remove(stored, term), c);
    }
}

internal static class EliminationTermPreview
{
    /// <summary>Runs the write's own rule on the stored list and reports the difference.</summary>
    public static async Task<HttpResponseData> Respond(
        IHandlerContext ctx,
        IEliminationTermsRepository repository,
        string term,
        Func<IReadOnlyList<string>, EliminationTermsChange> mutation,
        CancellationToken c)
    {
        var document = await repository.Get();
        IReadOnlyList<string> stored = document?.Terms ?? [];
        var change = mutation(stored);
        var next = change.Terms ?? stored;
        return await ctx.Ok(new EliminationTermPreviewResponse
        {
            Term = term,
            WouldBeAccepted = change.Rejection is null,
            WouldChange = change.Terms is not null,
            Added = next.Except(stored, StringComparer.Ordinal).ToArray(),
            Removed = stored.Except(next, StringComparer.Ordinal).ToArray(),
            CountBefore = stored.Count,
            CountAfter = next.Count,
            Error = change.Rejection
        }, c);
    }
}
