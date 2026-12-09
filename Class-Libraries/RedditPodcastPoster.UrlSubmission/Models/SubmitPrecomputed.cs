using RedditPodcastPoster.UrlSubmission.Categorisation;
using RedditPodcastPoster.UrlSubmission.Services;

namespace RedditPodcastPoster.UrlSubmission.Models;

/// <summary>
/// The owner route and categorised item a caller has already resolved for the same URL (#1697). A staged submit
/// categorises once for its guess and hands both to the PlanOnly submit, so the submitter does not repeat the owner
/// lookup or the categorise. The submitter uses them only on its owner-routed branch, where its own inputs are the same.
/// </summary>
public sealed record SubmitPrecomputed(EpisodeUrlRoute OwnerRoute, CategorisedItem Categorised);
