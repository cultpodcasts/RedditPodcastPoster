using RedditPodcastPoster.Catalogue.Authority;
using RedditPodcastPoster.Models.Episodes;
using RedditPodcastPoster.Models.Films;
using RedditPodcastPoster.UrlSubmission.Languages;

namespace RedditPodcastPoster.UrlSubmission.Models;

/// <param name="Episode">The podcast episode created / matched. Null for a news report / TV episode.</param>
/// <param name="ContentKind">
/// <see cref="Categorisation.SubmitClassification.NewsReport"/> or
/// <see cref="Categorisation.SubmitClassification.TvShowEpisode"/> when the channel belongs to a news organisation /
/// TV show, or when the item was kind-classified as one; <see cref="Categorisation.SubmitClassification.Film"/> for a
/// kind-classified film; null for a podcast episode.
/// </param>
/// <param name="PlayableId">The film / news report / TV episode id (with <paramref name="ContentKind"/>).</param>
/// <param name="ParentId">The news organisation / TV show id (with <paramref name="ContentKind"/>); null for a film.</param>
/// <param name="CatalogueSearchSource">Set when a news report / TV episode was saved: the host indexes it now.</param>
/// <param name="FilmSearchSource">Set when a film was saved: the host indexes it now.</param>
/// <param name="FilmServiceLinkConflict">
/// #1909: the chosen film already holds a different Spotify / Apple link; nothing was written. Reported by the probe
/// so the curation preflight answers 409 before anything is claimed.
/// </param>
public record DiscoverySubmitResult(
    DiscoverySubmitResultState State,
    Episode? Episode = null,
    string? ContentKind = null,
    Guid? PlayableId = null,
    Guid? ParentId = null,
    CatalogueSearchSource? CatalogueSearchSource = null,
    CatalogueLanguageHold? LanguageHold = null,
    CatalogueIdentityHold? IdentityHold = null,
    Film? FilmSearchSource = null,
    FilmServiceLinkConflict? FilmServiceLinkConflict = null
);
