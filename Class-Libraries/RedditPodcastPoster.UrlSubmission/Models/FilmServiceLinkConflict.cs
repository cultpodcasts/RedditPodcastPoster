namespace RedditPodcastPoster.UrlSubmission.Models;

/// <summary>
/// #1909: a curator attached a discovered Spotify / Apple episode to an existing film
/// (<see cref="SubmitOptions.TargetFilmId"/>), but the film already holds a <b>different</b> link for that service. A
/// film holds one link per service, so nothing was written; the curator decides (the same rule as Move to film, #1522).
/// </summary>
/// <param name="FilmId">The film the item was to be attached to.</param>
/// <param name="FilmName">The film's name, for the message.</param>
/// <param name="Service">Service key (<c>spotify</c> or <c>apple</c>).</param>
/// <param name="FilmUrl">The link the film holds now.</param>
/// <param name="SubmittedUrl">The link the discovered item resolved for the same service.</param>
public sealed record FilmServiceLinkConflict(
    Guid FilmId,
    string FilmName,
    string Service,
    Uri FilmUrl,
    Uri SubmittedUrl)
{
    /// <summary>Same wording as Move to film (#1522), so a curator reads one message for both.</summary>
    public string Message =>
        $"Film '{FilmName}' already has a different {Service} link ({FilmUrl}). A film holds one link for this service.";
}
