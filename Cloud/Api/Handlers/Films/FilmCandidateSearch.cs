using Api.Dtos;
using RedditPodcastPoster.Models.Films;
using RedditPodcastPoster.Models.Podcasts;
using RedditPodcastPoster.Models.Services;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using RedditPodcastPoster.UrlSubmission.Services;

namespace Api.Handlers.Films;

/// <summary>
/// #2058: the ranked film search shared by the episode page and discovery review. Reads <c>q</c> and <c>limit</c>
/// from the request and changes nothing.
/// </summary>
public static class FilmCandidateSearch
{
    public const int DefaultLimit = 10;
    public const int MaxLimit = 200;

    public static async Task<FilmCandidatesResponse> Run(
        IHandlerContext ctx,
        IFilmRepository films,
        FilmSearchSubject subject,
        CancellationToken c,
        bool? carriesFilms = null,
        bool? keepAsPodcast = null)
    {
        var catalogue = new List<Film>();
        await foreach (var film in films.GetAll().WithCancellation(c))
        {
            catalogue.Add(film);
        }

        var typed = ctx.Query("q")?.Trim();
        var limit = int.TryParse(ctx.Query("limit"), out var requested)
            ? Math.Clamp(requested, 1, MaxLimit)
            : DefaultLimit;
        var ranked = FilmCandidateRanker.Rank(subject, typed, catalogue);

        return new FilmCandidatesResponse
        {
            Query = string.IsNullOrEmpty(typed) ? subject.Title : typed,
            Total = ranked.Count,
            Films = ranked.Take(limit).Select(ToDto).ToArray(),
            CarriesFilms = carriesFilms,
            KeepAsPodcast = keepAsPodcast
        };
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
