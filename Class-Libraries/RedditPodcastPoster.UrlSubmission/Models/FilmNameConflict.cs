namespace RedditPodcastPoster.UrlSubmission.Models;

/// <summary>
/// A submit that would create a film whose name an existing film already holds (ignoring case). Nothing was written.
/// The same rule as film create, Move to film and Rename: a film's name is its address.
/// </summary>
/// <param name="FilmId">The film that holds the name.</param>
/// <param name="FilmName">That film's stored name.</param>
public sealed record FilmNameConflict(Guid FilmId, string FilmName)
{
    /// <summary>Same wording as film create and Move to film.</summary>
    public string Message => "A film with this name already exists";
}
