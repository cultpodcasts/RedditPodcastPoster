using RedditPodcastPoster.UrlSubmission.Categorisation;
using RedditPodcastPoster.UrlSubmission.Models;

namespace RedditPodcastPoster.UrlSubmission.Factories;

public interface IPodcastAndEpisodeFactory
{
    Task<CreatePodcastWithEpisodeResponse> CreatePodcastWithEpisode(
        CategorisedItem categorisedItem,
        string? podcastName = null,
        string? defaultLanguage = null);

    /// <summary>
    /// <see cref="CreatePodcastWithEpisode"/> for a plan that is only shown: the podcast has no file key, so nothing
    /// is claimed. Never save its result.
    /// </summary>
    Task<CreatePodcastWithEpisodeResponse> PreviewPodcastWithEpisode(
        CategorisedItem categorisedItem,
        string? podcastName = null,
        string? defaultLanguage = null);
}