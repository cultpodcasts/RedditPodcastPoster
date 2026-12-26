namespace RedditPodcastPoster.EpisodeLookup.Existence;

/// <summary>Whether a catalogue still has an episode with a given id.</summary>
public enum CatalogueExistence
{
    /// <summary>The catalogue returned the episode.</summary>
    Found,

    /// <summary>The catalogue said there is no such episode. Never an error, timeout or rate limit.</summary>
    NotFound,

    /// <summary>Nothing was learned.</summary>
    Error,

    /// <summary>The catalogue refused for rate; nothing was learned and the caller should stop asking.</summary>
    RateLimited
}

public sealed record CatalogueExistenceResult(CatalogueExistence State, string? Detail = null);
