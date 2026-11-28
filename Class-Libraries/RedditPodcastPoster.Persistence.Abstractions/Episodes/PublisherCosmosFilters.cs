using System.Linq.Expressions;
using Microsoft.Azure.Cosmos.Linq;
using RedditPodcastPoster.Models.Catalogue;
using RedditPodcastPoster.Models.Podcasts;

namespace RedditPodcastPoster.Persistence.Abstractions.Episodes;

/// <summary>
/// Cosmos LINQ predicates for publishers (Podcast, TvShow, NewsOrganisation).
/// </summary>
public static class PublisherCosmosFilters
{
    /// <summary>
    /// Not removed, and <c>latestReleased</c> is on or after <paramref name="since"/>.
    /// Same recently-active window the podcast candidate list uses. "Not removed" includes a stored
    /// <c>"removed": null</c>, as in C# (<see cref="Publisher.IsRemoved"/>), because Cosmos drops null under
    /// <c>removed = false</c> alone (#1102).
    /// </summary>
    /// <remarks>
    /// TV shows and news organisations use this filter. Podcast public surfaces use
    /// <see cref="ReleasedOnOrAfterListed"/> so unlisted series are excluded (#1606).
    /// </remarks>
    public static Expression<Func<TPublisher, bool>> ReleasedOnOrAfter<TPublisher>(DateTime since)
        where TPublisher : Publisher =>
        x => (!x.Removed.IsDefined() || x.Removed == null || x.Removed == false) &&
             x.LatestReleased.IsDefined() &&
             x.LatestReleased != null &&
             x.LatestReleased >= since;

    /// <summary>
    /// Recently-active <b>listed</b> podcasts: not removed, not unlisted, and
    /// <c>latestReleased</c> on or after <paramref name="since"/>. Shared by HomepagePublisher and
    /// <c>RecentEpisodeCandidatesProvider</c> (#1606). "Not unlisted" includes absent/null the same way
    /// "not removed" does (#1102).
    /// </summary>
    public static Expression<Func<Podcast, bool>> ReleasedOnOrAfterListed(DateTime since) =>
        x => (!x.Removed.IsDefined() || x.Removed == null || x.Removed == false) &&
             (!x.Unlisted.IsDefined() || x.Unlisted == null || x.Unlisted == false) &&
             x.LatestReleased.IsDefined() &&
             x.LatestReleased != null &&
             x.LatestReleased >= since;
}
