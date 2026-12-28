using Api.Resolvers;
using RedditPodcastPoster.Models.ContentKinds;
using RedditPodcastPoster.UrlShortening.Extensions;
using Podcast = RedditPodcastPoster.Models.Podcasts.Podcast;

namespace Api.Models;

/// <summary>
/// Which kind of playable an episode read model is, and where it lives on the site. Added to the episode GET
/// responses so a client can link any kind (the existing podcast fields are unchanged).
/// </summary>
/// <param name="ContentKind">Domain playable kind (<see cref="ContentKind"/>).</param>
/// <param name="ParentId">Podcast, news organisation/show or TV show id; null for a film.</param>
/// <param name="ParentName">Podcast, news organisation/show or TV show name; null for a film.</param>
/// <param name="Slug">Route segment: the parent name (a news show report uses the show name, desk reports use the
/// organisation name), or a film's own name.</param>
/// <param name="Path">Site path with the kind's short id (<see cref="CatalogueShortId.PlayablePath"/>),
/// e.g. <c>/news/{slug}/{shortId}</c>; a news report under a show is nested under its outlet,
/// <c>/news/{outlet}/{show}/{shortId}</c> (RPP #1652).</param>
public sealed record PlayableKind(
    ContentKind ContentKind,
    Guid? ParentId,
    string? ParentName,
    string Slug,
    string Path,
    Uri? IdentityImage = null,
    string[]? AlternativeTitles = null,
    bool ReleaseYearOnly = false)
{
    public static PlayableKind ForPodcastEpisode(Guid episodeId, Podcast podcast)
    {
        var name = podcast.Name.Trim();
        return new PlayableKind(
            ContentKind.Episode,
            podcast.Id,
            name,
            name,
            CatalogueShortId.PlayablePath(name, episodeId, ContentKind.Episode));
    }

    public static PlayableKind For(CataloguePlayableResolution resolution) =>
        new(
            resolution.ContentKind,
            resolution.ParentId,
            resolution.ParentName,
            resolution.Slug,
            PathFor(resolution),
            resolution.IdentityImage,
            resolution.AlternativeTitles,
            resolution.ReleaseYearOnly);

    /// <summary>
    /// A news report under a show is nested under its outlet, <c>/news/{outlet}/{show}/{shortId}</c> (RPP #1652;
    /// the projection carries the outlet). Every other kind keeps <see cref="CatalogueShortId.PlayablePath"/>.
    /// </summary>
    private static string PathFor(CataloguePlayableResolution resolution)
    {
        var id = resolution.Projection.Episode.Id;
        if (resolution.ContentKind == ContentKind.NewsReport &&
            resolution.Projection.NewsOrganisationName is { } outlet)
        {
            return CatalogueShortId.NewsShowReportPath(outlet, resolution.Slug, id);
        }

        return CatalogueShortId.PlayablePath(resolution.Slug, id, resolution.ContentKind);
    }
}
