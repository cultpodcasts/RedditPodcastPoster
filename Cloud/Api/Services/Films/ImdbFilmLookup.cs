using RedditPodcastPoster.Catalogue.Authority.Imdb;
using RedditPodcastPoster.Tmdb.Models;

namespace Api.Services.Films;

/// <summary>
/// The fallback for a film IMDb has and TMDB does not, shared by creating a film and looking its title up.
/// </summary>
public static class ImdbFilmLookup
{
    /// <summary>The IMDb title with exactly this id, or null: a near match to a mistyped id is never used.</summary>
    public static async Task<ImdbSuggestion?> FindAsync(
        IImdbSuggestionClient imdb,
        string imdbId,
        CancellationToken cancellationToken)
    {
        var suggestions = await imdb.SuggestAsync(imdbId, cancellationToken);
        return suggestions.FirstOrDefault(x => string.Equals(x.ImdbId, imdbId, StringComparison.Ordinal));
    }

    public static bool IsFilmType(ImdbSuggestion match) =>
        match.IsFilm || match.Type is "tvSpecial" or "short" or "video";

    /// <summary>What IMDb gives: title, year and sometimes a poster, with no TMDB id.</summary>
    public static TmdbMovieMetadata ToMetadata(ImdbSuggestion match) =>
        new(0, match.Title, null, null, null, null, match.ImageUrl, [], ReleaseYear: match.Year);
}
