using Api.Dtos;
using Api.Models;
using Api.Services.TitleCasingRules;
using Microsoft.Azure.Functions.Worker.Http;
using RedditPodcastPoster.Models.TitleCasing;

namespace Api.Handlers.TitleCasingRules;

/// <summary>Query: what the known-term PUT would do with the same body. Changes nothing.</summary>
public interface IPostKnownTermPreviewHandler
{
    Task<HttpResponseData> Handle(IHandlerContext ctx, TitleCasingRulesLanguageKnownTermAdd body, CancellationToken c);
}

/// <summary>Query: what the known-term DELETE would do. Changes nothing.</summary>
public interface IPostKnownTermDeletePreviewHandler
{
    Task<HttpResponseData> Handle(
        IHandlerContext ctx, TitleCasingRulesLanguageKnownTermDelete body, CancellationToken c);
}

public class PostKnownTermPreviewHandler(ITitleCasingRulesUpdateService service) : IPostKnownTermPreviewHandler
{
    public async Task<HttpResponseData> Handle(
        IHandlerContext ctx, TitleCasingRulesLanguageKnownTermAdd body, CancellationToken c) =>
        await KnownTermPreviewResponses.Respond(
            ctx, body.Term.Literal, await service.PreviewUpsertKnownTermAsync(body.Language, body.Term, c), c);
}

public class PostKnownTermDeletePreviewHandler(ITitleCasingRulesUpdateService service)
    : IPostKnownTermDeletePreviewHandler
{
    public async Task<HttpResponseData> Handle(
        IHandlerContext ctx, TitleCasingRulesLanguageKnownTermDelete body, CancellationToken c) =>
        await KnownTermPreviewResponses.Respond(
            ctx, body.Literal, await service.PreviewDeleteKnownTermAsync(body.Language, body.Literal, c), c);
}

/// <summary>200 with the plan (also when the write would refuse it), 500 when the reads failed.</summary>
internal static class KnownTermPreviewResponses
{
    public static async Task<HttpResponseData> Respond(
        IHandlerContext ctx, string? literal, KnownTermPreview preview, CancellationToken c)
    {
        if (preview.Status == TitleCasingRulesUpdateStatus.Failed)
        {
            return ctx.InternalError();
        }

        var accepted = preview.Status == TitleCasingRulesUpdateStatus.Ok;
        return await ctx.Ok(new KnownTermPreviewResponse
        {
            Language = preview.Language,
            Literal = literal?.Trim() ?? string.Empty,
            WouldBeAccepted = accepted,
            WouldChange = accepted && !Same(preview.Before, preview.After),
            Before = ToEntry(preview.Before),
            After = ToEntry(preview.After),
            Error = preview.Error
        }, c);
    }

    private static bool Same(KnownTermEntry? before, KnownTermEntry? after) =>
        before?.Literal == after?.Literal && before?.Pattern == after?.Pattern && before?.Options == after?.Options;

    private static KnownTermPreviewEntry? ToEntry(KnownTermEntry? entry) =>
        entry is null
            ? null
            : new KnownTermPreviewEntry { Literal = entry.Literal, Pattern = entry.Pattern, Options = entry.Options };
}
