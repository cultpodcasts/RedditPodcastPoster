using Microsoft.Azure.Functions.Worker;
using Microsoft.Azure.Functions.Worker.Middleware;
using RedditPodcastPoster.Persistence.Abstractions.Auditing;

namespace Indexer;

/// <summary>Sets the audit task of each Indexer function that writes playables (#1937).</summary>
public sealed class AuditActorMiddleware : IFunctionsWorkerMiddleware
{
    public static readonly IReadOnlyDictionary<string, string> TaskByFunction =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["Indexer"] = AuditTaskNames.IndexerEnrichment,
            ["Categoriser"] = AuditTaskNames.YouTubeCategoriser,
            ["YouTubeThumbnailRecheck"] = AuditTaskNames.YouTubeThumbnailRecheck,
            ["Tweet"] = AuditTaskNames.SocialPostTweet,
            ["Bluesky"] = AuditTaskNames.SocialPostBluesky,
            ["Poster"] = AuditTaskNames.SocialPostReddit
        };

    public async Task Invoke(FunctionContext context, FunctionExecutionDelegate next)
    {
        using var actor = TaskByFunction.TryGetValue(context.FunctionDefinition.Name, out var task)
            ? AuditActorAccessor.Begin(AuditActor.System(task))
            : null;
        await next(context);
    }
}
