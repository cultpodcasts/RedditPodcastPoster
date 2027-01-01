using Microsoft.Azure.Functions.Worker.Http;
using Api.Models;

namespace Api.Handlers.Episodes;

public interface IGetEpisodeHandler
{
    Task<HttpResponseData> Handle(
        IHandlerContext ctx,
        PodcastEpisodeRequestWrapper podcastEpisodeRequestWrapper,
        CancellationToken c);

    /// <summary>As <see cref="Handle"/>, but answers only what <see cref="Dtos.EpisodeEditFieldsDto"/> holds.</summary>
    Task<HttpResponseData> HandleEditFields(
        IHandlerContext ctx,
        PodcastEpisodeRequestWrapper podcastEpisodeRequestWrapper,
        CancellationToken c);
}
