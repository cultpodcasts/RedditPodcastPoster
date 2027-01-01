using Microsoft.Azure.Functions.Worker.Http;
using Microsoft.Extensions.Logging;
using Api.Dtos;
using Api.Dtos.Extensions;
using Api.Dtos.Mapping;
using Api.Models;
using Api.Services.Episodes;

namespace Api.Handlers.Episodes;

public class GetEpisodeHandler(
    IEpisodeGetService episodeGetService,
    EpisodeDtoMapper episodeDtoMapper,
    ILogger<GetEpisodeHandler> logger) : IGetEpisodeHandler
{
    public Task<HttpResponseData> Handle(
        IHandlerContext ctx,
        PodcastEpisodeRequestWrapper podcastEpisodeRequestWrapper,
        CancellationToken c) =>
        Get(ctx, podcastEpisodeRequestWrapper, async result => await ctx.Ok(
            await episodeDtoMapper.ToDto(
                result.Episode!,
                result.Podcast!,
                result.Subjects!,
                includeGuestSuggestions: true).WithKindAsync(result.Kind),
            c), c);

    public Task<HttpResponseData> HandleEditFields(
        IHandlerContext ctx,
        PodcastEpisodeRequestWrapper podcastEpisodeRequestWrapper,
        CancellationToken c) =>
        Get(ctx, podcastEpisodeRequestWrapper, async result => await ctx.Ok(
            new EpisodeEditFieldsDto
            {
                Id = result.Episode!.Id,
                PodcastId = result.Podcast!.Id,
                PodcastName = result.Podcast.Name,
                ContentKind = result.Kind!.ContentKind.ToDto(),
                Title = result.Episode.Title,
                Description = result.Episode.Description,
                Subjects = result.Episode.Subjects,
                SearchTerms = result.Episode.SearchTerms,
                Ignored = result.Episode.Ignored,
                Removed = result.Episode.IsRemoved()
            },
            c), c);

    private async Task<HttpResponseData> Get(
        IHandlerContext ctx,
        PodcastEpisodeRequestWrapper podcastEpisodeRequestWrapper,
        Func<EpisodeGetResult, Task<HttpResponseData>> found,
        CancellationToken c)
    {
        var result = await episodeGetService.GetAsync(podcastEpisodeRequestWrapper, c);

        return result.Status switch
        {
            EpisodeGetStatus.Ok => await found(result),
            EpisodeGetStatus.EpisodeNotFound =>
                await ctx.NotFound(new { message = "Episode not found." }, c),
            EpisodeGetStatus.PodcastNotFound =>
                await ctx.NotFound(new { message = "Podcast not found." }, c),
            EpisodeGetStatus.Failed =>
                await ctx.InternalError(ApiErrorResponse.Failure("Unable to retrieve episode"), c),
            _ => await LogAndFail(ctx, c)
        };
    }

    private async Task<HttpResponseData> LogAndFail(IHandlerContext ctx, CancellationToken c)
    {
        logger.LogError("Episode get failed with unexpected status.");
        return await ctx.InternalError(ApiErrorResponse.Failure("Unable to retrieve episode"), c);
    }
}
