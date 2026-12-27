using RedditPodcastPoster.Models.Discovery;
using RedditPodcastPoster.UrlSubmission.Categorisation;

namespace RedditPodcastPoster.UrlSubmission.Services;

/// <summary>
/// Suggest-only kind hints for an unmapped discovery item. Never files the item; the curator must confirm.
/// </summary>
public interface IDiscoveryKindSuggester
{
    /// <summary>
    /// Returns a prompt when the item looks like a TMDB film (title and runtime) or matches an existing
    /// film, TV show or news report. For a channel already mapped to a parent, only an existing film with an exact title (#1873). Null when nothing is worth offering.
    /// </summary>
    Task<DiscoveryKindHold?> SuggestAsync(DiscoveryResult discoveryResult, CancellationToken cancellationToken = default);

    /// <summary>
    /// The curator chose "Keep as podcast": record the catalogue films offered for this result on each live podcast
    /// holding it, so they are not offered to that podcast again (#1938).
    /// </summary>
    Task RememberKeptAsPodcastAsync(DiscoveryResult discoveryResult, CancellationToken cancellationToken = default);
}