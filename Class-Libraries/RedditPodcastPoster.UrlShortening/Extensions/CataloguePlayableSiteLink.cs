using RedditPodcastPoster.Models.Episodes;

namespace RedditPodcastPoster.UrlShortening.Extensions;

/// <summary>
/// Public site link for a TV episode, news report or film social post.
/// The podcast-shaped KV short link (<c>{podcastSafeName}/{episodeId}</c>) does not fit these kinds,
/// so posts link straight to the kind route the website serves
/// (<c>/tv/:slug/:query</c>, <c>/news/:slug/:query</c>, <c>/film/:slug/:query</c>).
/// Slug matches the website <c>cataloguePlayableLink</c>: the film's own name for Film,
/// the parent name for TV and news. A news report projected under its <see cref="Models.News.NewsShow"/> (the
/// resolver does this whenever <c>NewsReport.NewsShowId</c> is set) links to the nested
/// <c>/news/{outlet}/{show}/{query}</c> (RPP #1652, the website's <c>newsReportPageCommands</c>): the organisation is
/// always the first segment and the flat <c>/news/{show}/{query}</c> is never built. A desk report stays
/// <c>/news/{outlet}/{query}</c>.
/// </summary>
public static class CataloguePlayableSiteLink
{
    public const string SiteBase = "https://cultpodcasts.com";

    public static Uri For(PodcastEpisode item)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (!item.IsCataloguePlayable)
        {
            throw new ArgumentException("Podcast episodes use the shortener, not a catalogue site link.", nameof(item));
        }

        if (item.NewsOrganisationName is { } outlet)
        {
            // A report under a news show: the outlet is the first segment, the show (the projected podcast) the second.
            if (string.IsNullOrWhiteSpace(outlet))
            {
                throw new InvalidOperationException(
                    $"News report '{item.Episode.Id}' is under show '{item.Podcast.Name}' but has no organisation name, so its nested site link cannot be built.");
            }

            return new Uri(SiteBase + CatalogueShortId.NewsShowReportPath(outlet, item.Podcast.Name, item.Episode.Id));
        }

        var slug = item.IsFilm ? item.Episode.Title : item.Podcast.Name;
        return new Uri(SiteBase + CatalogueShortId.PlayablePath(slug.Trim(), item.Episode.Id, item.ContentKind));
    }
}
