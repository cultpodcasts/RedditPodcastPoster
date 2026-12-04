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

    Task<HttpResponseData> HandleBacklogPreview(
        IHandlerContext ctx,
        string podcastName,
        CancellationToken c);
}
