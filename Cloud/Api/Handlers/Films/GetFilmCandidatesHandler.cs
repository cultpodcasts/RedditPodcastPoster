using Microsoft.Azure.Functions.Worker.Http;
using Microsoft.Extensions.Logging;
using Api.Dtos;
using Api.Models;
using RedditPodcastPoster.Models.Films;
using RedditPodcastPoster.Models.Podcasts;
using RedditPodcastPoster.Models.Services;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using RedditPodcastPoster.UrlSubmission.Services;

namespace Api.Handlers.Films;

/// <summary>#2058: ranks existing films for one episode. A query: it changes nothing.</summary>
public class GetFilmCandidatesHandler(
    IEpisodeRepository episodes,
    IFilmRepository films,
    ILogger<GetFilmCandidatesHandler> logger) : IGetFilmCandidatesHandler
{
    public const int DefaultLimit = 10;
    public const int MaxLimit = 200;

    public async Task<HttpResponseData> Handle(IHandlerContext ctx, FilmCandidatesQuery query, CancellationToken c)
    {
        try
        {
            var episode = await episodes.GetEpisode(query.PodcastId, query.EpisodeId);
            if (episode is null)
            {
                return await ctx.NotFound(ApiErrorResponse.Failure("Unable to find the episode"), c);
            }

            var catalogue = new List<Film>();
            await foreach (var film in films.GetAll().WithCancellation(c))
            {
                catalogue.Add(film);
            }

            var typed = ctx.Query("q")?.Trim();
            var limit = int.TryParse(ctx.Query("limit"), out var requested)
                ? Math.Clamp(requested, 1, MaxLimit)
                : DefaultLimit;
            var ranked = FilmCandidateRanker.Rank(
                new FilmSearchSubject(
                    episode.Title,
                    episode.Description,
                    episode.Subjects,
                    episode.Length,
                    episode.Release == default ? null : episode.Release.Year),
                typed,
                catalogue);

            return await ctx.Ok(new FilmCandidatesResponse
            {
                Query = string.IsNullOrEmpty(typed) ? episode.Title : typed,
                Total = ranked.Count,
                Films = ranked.Take(limit).Select(ToDto).ToArray()
            }, c);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogError(exception,
                "Failed to rank films for episode '{EpisodeId}' of podcast '{PodcastId}'.",
                query.EpisodeId, query.PodcastId);
            return await ctx.InternalError(ApiErrorResponse.Failure("Unable to search films"), c);
        }
    }

    private static FilmCandidateDto ToDto(FilmCandidate candidate)
    {
        var film = candidate.Film;
        return new FilmCandidateDto
        {
            Id = film.Id,
            Name = film.Name,
            Year = film.Release?.ToSortUtc().Year,
            Description = film.Description,
            Subjects = film.Subjects.ToArray(),
            Duration = film.Length > TimeSpan.Zero ? film.Length.ToString() : null,
            Image = ImageOf(film),
            Match = candidate.Strength.ToString().ToLowerInvariant()
        };
    }

    private static Uri? ImageOf(Film film) =>
        new[] { ServiceKeys.YouTube, ServiceKeys.Spotify, ServiceKeys.Apple }
            .Select(key => film.Services?.GetValueOrDefault(key)?.Image)
            .Concat(film.Services?.Values.Select(link => link?.Image) ?? [])
            .FirstOrDefault(image => image is not null)
        ?? FilmDisplayImage.PreferIdentityOrTrailer(film);
}
