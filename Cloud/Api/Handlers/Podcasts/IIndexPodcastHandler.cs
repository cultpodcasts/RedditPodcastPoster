using Api.Models;
using Microsoft.Azure.Functions.Worker.Http;

namespace Api.Handlers.Podcasts;

public interface IIndexPodcastHandler
{
    Task<HttpResponseData> Handle(
        IHandlerContext ctx,
        string podcastName,
        CancellationToken c);

    Task<HttpResponseData> HandleBacklog(
        IHandlerContext ctx,
        PodcastBacklogIndexRequest request,
        CancellationToken c);

    /// <summary>Query: the backlog-confirm job status of the podcast (#1668).</summary>
    Task<HttpResponseData> HandleBacklogStatus(
        IHandlerContext ctx,
        string podcastName,
        CancellationToken c);

    Task<HttpResponseData> HandleBacklogPreview(
        IHandlerContext ctx,
        string podcastName,
        CancellationToken c);
}
