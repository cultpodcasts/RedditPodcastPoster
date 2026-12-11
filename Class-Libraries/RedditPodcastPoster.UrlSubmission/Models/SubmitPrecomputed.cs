using RedditPodcastPoster.PodcastServices.Abstractions.Models;
using RedditPodcastPoster.UrlSubmission.Categorisation;
using RedditPodcastPoster.UrlSubmission.Services;

namespace RedditPodcastPoster.UrlSubmission.Models;

/// <summary>
/// The owner route and categorised item a caller resolved for one submit (#1697), with the inputs they were resolved
/// from. The submitter uses them only when <see cref="Matches"/> holds for the submit it is running; otherwise it
/// routes and categorises again, as an unpaired submit does.
/// </summary>
public sealed record SubmitPrecomputed(
    Uri Url,
    IndexingContext IndexingContext,
    bool MatchOtherServices,
    NonPodcastServiceItemMetaData? PrefetchedMeta,
    bool RefreshMeta,
    EpisodeUrlRoute OwnerRoute,
    CategorisedItem Categorised)
{
    /// <summary>True when the submit has the same URL, indexing context and categorisation options as this pair.</summary>
    public bool Matches(Uri url, IndexingContext indexingContext, SubmitOptions options) =>
        Url == url
        && Equals(IndexingContext, indexingContext)
        && MatchOtherServices == options.MatchOtherServices
        && RefreshMeta == options.RefreshMeta
        && ReferenceEquals(PrefetchedMeta, options.PrefetchedMeta);
}
