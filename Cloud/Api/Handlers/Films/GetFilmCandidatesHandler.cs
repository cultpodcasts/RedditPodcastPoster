using Microsoft.Azure.Functions.Worker.Http;
using Microsoft.Extensions.Logging;
using Api.Dtos;
using Api.Models;
using RedditPodcastPoster.Models.Podcasts;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using RedditPodcastPoster.UrlSubmission.Services;

namespace Api.Handlers.Films;

/// <summary>#2058: ranks existing films for one episode. A query: it changes nothing.</summary>
public class GetFilmCandidatesHandler(
    IEpisodeRepository episodes,
    IFilmRepository films,
    ILogger<GetFilmCandidatesHandler> logger) : IGetFilmCandidatesHandler
{
    public const int DefaultLimit = FilmCandidateSearch.DefaultLimit;

    public async Task<HttpResponseData> Handle(IHandlerContext ctx, FilmCandidatesQuery query, CancellationToken c)
    {
        try
        {
            var episode = await episodes.GetEpisode(query.PodcastId, query.EpisodeId);
            if (episode is null)
            {
                return await ctx.NotFound(ApiErrorResponse.Failure("Unable to find the episode"), c);
            }

            return await ctx.Ok(
                await FilmCandidateSearch.Run(
                    ctx,
                    films,
                    new FilmSearchSubject(
                        episode.Title,
                        episode.Description,
                        episode.Subjects,
                        episode.Length,
                        episode.Release == default ? null : episode.Release.Year),
                    c,
                    keepAsPodcast: episode.KeepAsPodcast),
                c);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogError(exception,
                "Failed to rank films for episode '{EpisodeId}' of podcast '{PodcastId}'.",
                query.EpisodeId, query.PodcastId);
            return await ctx.InternalError(ApiErrorResponse.Failure("Unable to search films"), c);
        }
    }
}
