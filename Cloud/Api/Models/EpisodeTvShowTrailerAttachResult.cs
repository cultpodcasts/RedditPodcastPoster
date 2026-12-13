namespace Api.Models;

public enum EpisodeTvShowTrailerAttachStatus
{
    Accepted,
    /// <summary>The podcast, episode, or TV show does not exist.</summary>
    NotFound,
    /// <summary>The request is invalid, the episode or TV show is removed, or the episode has no link.</summary>
    BadRequest,
    /// <summary>
    /// Another TV show already holds this episode as a trailer, several TV shows have the name, the episode id is
    /// already a TV episode or a film, another attach of this episode is in progress (<c>TvShowId</c> names the other show),
    /// or a new show's name is a live <c>tv/{name}</c> redirect source or could not be checked
    /// (<see cref="EpisodeTvShowTrailerAttachResult.RedirectKey"/> / <see cref="EpisodeTvShowTrailerAttachResult.Retryable"/>, #1790).
    /// </summary>
    Conflict,
    Failed
}

public record EpisodeTvShowTrailerAttachResult(
    EpisodeTvShowTrailerAttachStatus Status,
    Guid? TvShowId = null,
    string? Name = null,
    string? Error = null,
    bool FailureIndexing = false,
    bool ShowCreated = false)
{
    /// <summary>True when the refusal is transient (the redirect store could not be read): re-send shortly.</summary>
    public bool Retryable { get; init; }

    /// <summary>The live <c>tv/{name}</c> redirect that blocked creating the show, and where it points (#1790).</summary>
    public string? RedirectKey { get; init; }

    public string? RedirectTarget { get; init; }
}

