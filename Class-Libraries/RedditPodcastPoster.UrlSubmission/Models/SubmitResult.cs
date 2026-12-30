using RedditPodcastPoster.UrlSubmission.Planning;
using RedditPodcastPoster.Catalogue.Authority;
using RedditPodcastPoster.Models.Episodes;
using RedditPodcastPoster.Models.Films;
using RedditPodcastPoster.Models.Podcasts;
using RedditPodcastPoster.UrlSubmission.Languages;
using RedditPodcastPoster.UrlSubmission.Services;

namespace RedditPodcastPoster.UrlSubmission.Models;

public record SubmitResult(
    SubmitResultState EpisodeResult,
    SubmitResultState PodcastResult,
    SubmitEpisodeDetails? SubmitEpisodeDetails = null,
    Episode? Episode = null,
    Podcast? Podcast = null,
    string? ContentKind = null,
    Guid? PlayableId = null,
    bool Rejected = false,
    bool RequiresCurator = false,
    CatalogueSearchSource? CatalogueSearchSource = null,
    bool DefaultLanguageFromDetection = false,
    CatalogueLanguageHold? LanguageHold = null,
    CatalogueIdentityHold? IdentityHold = null,
    // Set when a film was saved: the host uploads its search document now, not on the next pull index.
    Film? FilmSearchSource = null,
    // Why the URL was rejected, shown to the submitter. Null when not rejected or when no reason is given.
    string? RejectionMessage = null,
    // #1416: nothing was written; the curator must choose overwrite or create-new for this stored episode.
    ServiceLinkConflictHold? ServiceLinkConflict = null,
    // #1416 overwrite: the new episode now holding the stored episode's old links. Saved; the host indexes it.
    Episode? SplitOffEpisode = null,
    // #1681: with SubmitOptions.PlanOnly, the writes this submit would make. Null on every committed submit.
    SubmitPlan? Plan = null,
    // #1792: nothing was written because the name of the organisation, TV show or film this submit would create is a
    // live redirect source (Blocked), or the redirect store could not be read (Unavailable, retryable). Always set
    // together with Rejected, so a path that only knows Rejected still refuses and writes nothing.
    CatalogueNameRedirectRefusal? NameRedirectRefusal = null,
    // #1909: nothing was written because the film the curator chose already holds a different Spotify / Apple link than
    // the submitted one. Always set together with Rejected (and RejectionMessage), like NameRedirectRefusal.
    FilmServiceLinkConflict? FilmServiceLinkConflict = null,
    // Nothing was written because another film already holds the name of the film this submit would create. Always set
    // together with Rejected (and RejectionMessage), like NameRedirectRefusal.
    FilmNameConflict? FilmNameConflict = null
)
{
    public override string ToString()
    {
        var results = new List<string>
        {
            $"Podcast-Result: '{PodcastResult.ToString()}'",
            $"episode-Result: '{EpisodeResult.ToString()}'"
        };

        if (Podcast != null)
        {
            results.Add($"podcast-id: '{Podcast.Id}'");
        }

        if (Episode != null)
        {
            results.Add($"episode-id: '{Episode.Id}'");
        }

        if (ContentKind != null)
        {
            results.Add($"content-kind: '{ContentKind}'");
        }

        if (PlayableId != null)
        {
            results.Add($"playable-id: '{PlayableId}'");
        }

        if (Rejected)
        {
            results.Add("rejected: 'True'");
        }

        if (RejectionMessage != null)
        {
            results.Add($"rejection-message: '{RejectionMessage}'");
        }

        if (NameRedirectRefusal != null)
        {
            results.Add($"name-redirect-refusal: '{NameRedirectRefusal.Outcome}'");
        }

        if (FilmServiceLinkConflict != null)
        {
            results.Add(
                $"film-service-link-conflict: film-id '{FilmServiceLinkConflict.FilmId}', service '{FilmServiceLinkConflict.Service}'");
        }

        if (FilmNameConflict != null)
        {
            results.Add($"film-name-conflict: film-id '{FilmNameConflict.FilmId}'");
        }

        if (RequiresCurator)
        {
            results.Add("requires-curator: 'True'");
        }

        if (ServiceLinkConflict != null)
        {
            results.Add(
                $"service-link-conflict: episode-id '{ServiceLinkConflict.EpisodeId}', services '{string.Join("', '", ServiceLinkConflict.Links.Select(x => x.Service))}'");
        }

        if (SplitOffEpisode != null)
        {
            results.Add($"split-off-episode-id: '{SplitOffEpisode.Id}'");
        }

        if (SubmitEpisodeDetails != null)
        {
            results.Add(
                $"spotify: {SubmitEpisodeDetails.Spotify}, apple: {SubmitEpisodeDetails.Apple}, youtube: {SubmitEpisodeDetails.YouTube}");
            if (SubmitEpisodeDetails.ExtraServiceKeys is { Length: > 0 } extraKeys)
            {
                results.Add($"extra-service-keys: '{string.Join("', '", extraKeys)}'");
            }

            if (SubmitEpisodeDetails.Subjects != null)
            {
                results.Add($"subjects: '{string.Join("', '", SubmitEpisodeDetails.Subjects)}'");
            }

            if (SubmitEpisodeDetails.People != null)
            {
                results.Add(
                    $"people: '{string.Join("', '", SubmitEpisodeDetails.People.Select(x => x.Person.Name))}'");
            }
        }

        return string.Join(", ", results);
    }
}
