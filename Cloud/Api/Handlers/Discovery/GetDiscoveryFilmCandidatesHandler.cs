using Api.Dtos;
using Api.Handlers.Films;
using Api.Models;
using Microsoft.Azure.Functions.Worker.Http;
using Microsoft.Extensions.Logging;
using RedditPodcastPoster.Models.Discovery;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using RedditPodcastPoster.UrlSubmission.Services;

namespace Api.Handlers.Discovery;

public interface IGetDiscoveryFilmCandidatesHandler
{
    Task<HttpResponseData> Handle(IHandlerContext ctx, DiscoveryFilmCandidatesQuery query, CancellationToken c);
}

/// <summary>
/// #2058: ranks existing films for one result in the discovery queue. A query: it changes nothing. With nothing
/// typed, only a result on a film podcast is searched.
/// </summary>
public class GetDiscoveryFilmCandidatesHandler(
    IDiscoveryResultsRepository discoveryResults,
    IFilmRepository films,
    IDiscoveryKindSuggester discoveryKindSuggester,
    ILogger<GetDiscoveryFilmCandidatesHandler> logger) : IGetDiscoveryFilmCandidatesHandler
{
    public async Task<HttpResponseData> Handle(
        IHandlerContext ctx,
        DiscoveryFilmCandidatesQuery query,
        CancellationToken c)
    {
        try
        {
            var result = await Find(query.ResultId, c);
            if (result is null)
            {
                return await ctx.NotFound(ApiErrorResponse.Failure("Unable to find the discovery result"), c);
            }

            var carriesFilms = await discoveryKindSuggester.IsOnFilmPodcastAsync(result, c);
            var title = result.EpisodeName ?? "";
            if (!carriesFilms && string.IsNullOrWhiteSpace(ctx.Query("q")))
            {
                return await ctx.Ok(new FilmCandidatesResponse {Query = title, CarriesFilms = false}, c);
            }

            return await ctx.Ok(
                await FilmCandidateSearch.Run(
                    ctx,
                    films,
                    new FilmSearchSubject(
                        title,
                        result.Description ?? "",
                        result.Subjects.ToArray(),
                        result.Length ?? TimeSpan.Zero,
                        result.Released == default ? null : result.Released.Year),
                    c,
                    carriesFilms),
                c);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogError(exception,
                "Failed to rank films for discovery-result '{DiscoveryResultId}'.", query.ResultId);
            return await ctx.InternalError(ApiErrorResponse.Failure("Unable to search films"), c);
        }
    }

    private async Task<DiscoveryResult?> Find(Guid resultId, CancellationToken c)
    {
        await foreach (var document in discoveryResults.GetAllUnprocessed().WithCancellation(c))
        {
            var found = document.DiscoveryResults.FirstOrDefault(x => x.Id == resultId);
            if (found is not null)
            {
                return found;
            }
        }

        return null;
    }
}
