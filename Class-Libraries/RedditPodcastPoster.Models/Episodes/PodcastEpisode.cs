using RedditPodcastPoster.Models.ContentKinds;
using RedditPodcastPoster.Models.Podcasts;

namespace RedditPodcastPoster.Models.Episodes;

/// <summary>
/// Pairs a detached `Podcast` with a detached `Episode`.
/// For social posting, a TV episode, news report or film is projected into the same shape with
/// <see cref="ContentKind"/> set: <see cref="Podcast"/> then stands for the TV show / news organisation
/// (or the film itself), and <see cref="Episode"/> for the playable. Projections are never saved as
/// podcasts or episodes.
/// </summary>
public record PodcastEpisode(PodcastBase Podcast, Episode Episode)
{
    /// <summary>Null for a podcast episode; otherwise <c>TvShowEpisode</c>, <c>NewsReport</c> or <c>Film</c>.</summary>
    public string? ContentKind { get; init; }

    /// <summary>
    /// Set only on the projection of a <c>NewsReport</c> under a <c>NewsShow</c> (RPP #1652): the owning news
    /// organisation's name, the outlet segment of the nested site path <c>/news/{outlet}/{show}/{id}</c>
    /// (<see cref="Podcast"/> is then the show). Null for a desk report, a podcast episode, TV episode or film.
    /// The catalogue social-post filter rewraps pairs, so it must restore this alongside <see cref="ContentKind"/>.
    /// </summary>
    public string? NewsOrganisationName { get; init; }

    public bool IsCataloguePlayable => ContentKind is
        nameof(ContentKinds.ContentKind.TvShowEpisode) or
        nameof(ContentKinds.ContentKind.NewsReport) or
        nameof(ContentKinds.ContentKind.Film);

    public bool IsFilm => ContentKind == nameof(ContentKinds.ContentKind.Film);
}
