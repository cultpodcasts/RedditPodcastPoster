using RedditPodcastPoster.UrlSubmission.Categorisation;
using RedditPodcastPoster.UrlSubmission.Models;

namespace RedditPodcastPoster.UrlSubmission.Processors;

public interface IPodcastProcessor
{
    Task<SubmitResult> AddEpisodeToExistingPodcast(CategorisedItem categorisedItem);

    /// <summary>
    /// #1892: a refusal when this item would create a new episode under the matched podcast and its title carries the
    /// 📱 mobile-version indicator; <c>null</c> otherwise (including when a stored episode matches). Pure: no writes.
    /// </summary>
    SubmitResult? RefuseMobileVersionCreate(CategorisedItem categorisedItem);
}
