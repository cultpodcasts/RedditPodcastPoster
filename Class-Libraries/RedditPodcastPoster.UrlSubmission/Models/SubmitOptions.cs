using RedditPodcastPoster.Catalogue.Authority;
using RedditPodcastPoster.Episodes;
using RedditPodcastPoster.Episodes.Logging;
using RedditPodcastPoster.Models.StagedSubmissions;
using RedditPodcastPoster.PodcastServices.Abstractions.Models;
using RedditPodcastPoster.UrlSubmission.Categorisation;
using RedditPodcastPoster.UrlSubmission.Languages;

namespace RedditPodcastPoster.UrlSubmission.Models;

/// <param name="RefreshMeta">
/// Force streaming page meta extract even if the URL is already known (SubmitUrl <c>-r</c>).
/// Overwrite vs fill-missing enrichment is chosen at the composition root by which
/// <c>IEpisodeEnricher</c> is registered — not by this flag.
/// </param>
/// <param name="Parent">
/// File the URL under this news organisation / TV show (by id) and never create a podcast. Exclusive with
/// <paramref name="PodcastId"/> / <paramref name="PodcastName"/>.
/// </param>
/// <param name="EnrichOnly">
/// News organisation / TV show submits only: the URL may enrich (or match) a stored news report / TV episode but never
/// creates one. Discovery sets it for a result's extra URLs once its item exists, so one discovered episode is one item.
/// </param>
/// <param name="ServiceLinkConflict">
/// What a Spotify / Apple submit does when it matches a stored episode that already carries a different id for that
/// service (#1416). Defaults to <see cref="ServiceLinkConflictChoice.CreateNew"/>, the behaviour before #1416, for
/// callers with no curator prompt; the curator Submit URL API asks with <see cref="ServiceLinkConflictChoice.Prompt"/>.
/// </param>
/// <param name="ServiceLinkConflictEpisodeId">
/// With <see cref="ServiceLinkConflictChoice.Overwrite"/>: the held episode the curator answered for. An answer for any
/// other episode is asked again.
/// </param>
/// <param name="PlanOnly">
/// Staged submits (#1211 / #1681): run every gate, match and enrichment as a persisting submit, but write nothing.
/// A create path returns its <see cref="Planning.SubmitPlan"/> on <see cref="SubmitResult.Plan"/> instead of committing
/// it, and skips the post-commit hero promote; an ETag-guarded enrich of an existing catalogue item returns its preview
/// result with no plan. Defaults to false, and no caller sets it yet, so today's submits are unchanged.
/// </param>
/// <param name="Precomputed">
/// The owner route and categorised item for this URL, already resolved by the caller (#1697). Used only on the
/// owner-routed branch, so the URL is not routed or categorised a second time. Null when the caller did not resolve them.
/// </param>
/// <param name="Preview">
/// With <paramref name="PlanOnly"/>, for a plan that is shown and thrown away (#2172): a new podcast takes no file key,
/// so nothing at all is written. Never set it for a plan that may be committed.
/// </param>
/// <param name="StageOnly">
/// Staging only (#2253): the link becomes a staged item or nothing is written at all, whatever the catalogue already
/// holds. Set for a supervised submitter's Discovery picks.
/// </param>
/// <param name="SubmitterNotes">Stored on the staged item. Only read with <paramref name="StageOnly"/>.</param>
/// <param name="KeepAsPodcast">
/// Staging only (#2284): the curator answered "Keep as podcast" for this discovery result, so it is saved on the staged
/// podcast episode's choices and applied when the episode is created.
/// </param>
/// <param name="FilmTitle">
/// The name a new film will be saved under, when the caller replaces the scraped title (a staged commit with the
/// curator's title edit). The film name rules are checked against it. Null or blank means the scraped title.
/// </param>
public record SubmitOptions(
    Guid? PodcastId,
    bool MatchOtherServices,
    bool PersistToDatabase = true,
    bool CreatePodcast = false,
    string? PodcastName = null,
    EpisodeCreationSource CreationSource = EpisodeCreationSource.SubmitUrl,
    NonPodcastServiceItemMetaData? PrefetchedMeta = null,
    bool RefreshMeta = false,
    SubmitClassificationSignals? ClassificationSignals = null,
    CatalogueParentTarget? Parent = null,
    bool EnrichOnly = false,
    bool EnforceLanguageGate = false,
    IReadOnlyCollection<string>? SupportedLanguageCodes = null,
    CatalogueLanguageChoice LanguageChoice = CatalogueLanguageChoice.Unset,
    bool LanguageProbe = false,
    CatalogueIdentityChoice IdentityChoice = CatalogueIdentityChoice.Unset,
    string? SelectedIdentityKey = null,
    DiscoveryKindChoice KindChoice = DiscoveryKindChoice.Unset,
    string? SelectedKindKey = null,
    Guid? TargetFilmId = null,
    Guid? TargetNewsOrganisationId = null,
    Guid? TargetNewsReportId = null,
    ServiceLinkConflictChoice ServiceLinkConflict = ServiceLinkConflictChoice.CreateNew,
    Guid? ServiceLinkConflictEpisodeId = null,
    bool PlanOnly = false,
    SubmitPrecomputed? Precomputed = null,
    bool Preview = false,
    bool StageOnly = false,
    StagedSubmitterNotes? SubmitterNotes = null,
    string? FilmTitle = null,
    bool KeepAsPodcast = false);
