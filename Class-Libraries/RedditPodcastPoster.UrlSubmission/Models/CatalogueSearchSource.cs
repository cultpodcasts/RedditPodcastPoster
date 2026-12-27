using RedditPodcastPoster.Models.Catalogue;
using RedditPodcastPoster.Models.Episodes;
using RedditPodcastPoster.Models.Podcasts;

namespace RedditPodcastPoster.UrlSubmission.Models;

/// <summary>
/// What the host needs to index a just-saved news report / TV episode immediately: the parent as a
/// transient podcast and the episode view of the playable (same id). The search key is the playable id.
/// When <paramref name="SeriesName"/> is set (e.g. owning <c>NewsOrganisation.Name</c> for a <c>NewsShow</c>),
/// immediate indexing writes it into <c>seriesName</c> instead of <c>Parent.Name</c>.
/// </summary>
public sealed record CatalogueSearchSource(
    Podcast Parent,
    Episode Episode,
    CatalogueParentKind Kind,
    string? SeriesName = null);
