using RedditPodcastPoster.Catalogue.Authority;

namespace Api.Models;

public enum EpisodeTrailerAttachStatus
{
    Accepted,
    /// <summary>The podcast, episode, or film does not exist.</summary>
    NotFound,
    /// <summary>The episode or film is removed, the episode has no link, or the episode is the film.</summary>
    BadRequest,
    /// <summary>
    /// Another film already holds this episode as a trailer (<c>FilmId</c> is that film), or a new film's name is a live
    /// <c>film/{name}</c> redirect source or could not be checked
    /// (<see cref="EpisodeTrailerAttachResult.RedirectKey"/> / <see cref="EpisodeTrailerAttachResult.Retryable"/>, #1791).
    /// </summary>
    Conflict,
    Failed,
    /// <summary>With <c>createFilm</c>: the new film's identity is ambiguous; nothing was written (200 with candidates).</summary>
    IdentityDecisionRequired,
    /// <summary>With <c>createFilm</c>: the curator cancelled the identity prompt; nothing was written.</summary>
    Cancelled
}

public record EpisodeTrailerAttachResult(
    EpisodeTrailerAttachStatus Status,
    Guid? FilmId = null,
    string? Name = null,
    string? Error = null,
    bool FailureIndexing = false,
    bool FilmCreated = false,
    CatalogueIdentityHold? IdentityHold = null)
{
    /// <summary>True when the refusal is transient (the redirect store could not be read): re-send shortly.</summary>
    public bool Retryable { get; init; }

    /// <summary>The live <c>film/{name}</c> redirect that blocked creating the film, and where it points (#1791).</summary>
    public string? RedirectKey { get; init; }

    public string? RedirectTarget { get; init; }
}
