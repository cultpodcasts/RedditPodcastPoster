using Api.Models;
using Api.Services.Episodes;
using Api.Services.SubmitUrl;
using Microsoft.Extensions.Logging;
using RedditPodcastPoster.EntitySearchIndexer.Services;
using RedditPodcastPoster.Models.Catalogue;
using RedditPodcastPoster.Models.Discovery;
using RedditPodcastPoster.Models.Films;
using RedditPodcastPoster.Models.Languages;
using RedditPodcastPoster.Models.Podcasts;
using RedditPodcastPoster.Episodes.Logging;
using RedditPodcastPoster.PodcastServices.Abstractions;
using RedditPodcastPoster.PodcastServices.Abstractions.Models;
using RedditPodcastPoster.Persistence.Abstractions.Episodes;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using RedditPodcastPoster.Catalogue.Authority;
using RedditPodcastPoster.UrlSubmission.Adaptors;
using RedditPodcastPoster.UrlSubmission.Categorisation;
using RedditPodcastPoster.UrlSubmission.Languages;
using RedditPodcastPoster.UrlSubmission.Models;
using RedditPodcastPoster.UrlSubmission.Services;
using RedditPodcastPoster.UrlSubmission.Submitters;
using Microsoft.Extensions.Options;
using RedditPodcastPoster.Models.StagedSubmissions;
using RedditPodcastPoster.UrlSubmission.Staging;
using Podcast = RedditPodcastPoster.Models.Podcasts.Podcast;

namespace Api.Services.Discovery;

public class DiscoveryCurationSubmitService(
    IDiscoveryResultsService discoveryResultsService,
    IDiscoveryUrlSubmitter discoveryUrlSubmitter,
    IEpisodeSearchIndexerService searchIndexerService,
    IPlayableSearchDocumentSwap playableSearch,
    ICatalogueSubmitD1Push d1Push,
    IPodcastRepository podcastRepository,
    IPodcastService podcastService,
    ILookupRepository lookupRepository,
    IDiscoveryKindSuggester discoveryKindSuggester,
    IStagedSubmissionService stagedSubmissionService,
    ISubmitResultAdaptor submitResultAdaptor,
    IOptions<SubmitStagingOptions> submitStagingOptions,
    IDiscoveryIdentityHoldRecorder identityHoldRecorder,
    IEpisodeKeepAsPodcastService keepAsPodcast,
    ILogger<DiscoveryCurationSubmitService> logger) : IDiscoveryCurationSubmitService
{
    public async Task<DiscoveryCurationSubmitResult> SubmitAsync(
        DiscoverySubmitRequest request,
        CancellationToken cancellationToken) =>
        await PreflightAsync(request, cancellationToken) ??
        await IngestAsync(request, held: false, cancellationToken);

    public async Task<DiscoveryCurationSubmitResult?> PreflightAsync(
        DiscoverySubmitRequest request,
        CancellationToken cancellationToken)
    {
        if (submitStagingOptions.Value.Enabled)
        {
            // Flag on: language, identity and kind are decided on the staged document in the Add dialog (S9, #1686),
            // so discovery asks nothing up front. A cancelled item is still dropped by the ingest.
            // "Keep as podcast" is still remembered, so the declined film is not offered again (#1938, #2284).
            await RememberDeclinedFilms(WithoutCancelled(request));
            return null;
        }

        var hadResultIds = request.ResultIds.Length > 0;
        request = WithoutCancelled(request);
        if (hadResultIds && request.ResultIds.Length == 0)
        {
            return AllCancelled();
        }

        try
        {
            return await PreflightLanguages(request, await SupportedLanguageCodes());
        }
        catch (Exception e)
        {
            logger.LogError(e, "Language probe failed before discovery reports were claimed.");
            return Failed([]);
        }
    }

    public Task<DiscoveryCurationSubmitResult> ApplyHeldAsync(
        DiscoverySubmitRequest request,
        CancellationToken cancellationToken) =>
        IngestAsync(request, held: true, cancellationToken);

    private static DiscoveryCurationSubmitResult AllCancelled() =>
        new(DiscoveryCurationSubmitStatus.Ok,
            new DiscoverySubmitOutcome("Success", false, [],
                new RedditPodcastPoster.EntitySearchIndexer.Models.EntitySearchIndexerResponse()));

    public async Task<DiscoveryCurationSubmitResult> StageSupervisedAsync(
        DiscoverySubmitRequest request,
        CancellationToken cancellationToken)
    {
        var documentIds = request.DiscoveryResultsDocumentIds.Distinct().ToArray();
        var picks = request.ResultIds.Distinct().ToArray();
        try
        {
            var documents = await discoveryResultsService.GetDocuments(documentIds);
            var missing = documentIds.Where(id => documents.All(d => d.Id != id)).ToArray();
            if (documentIds.Length == 0 || missing.Length > 0)
            {
                return new DiscoveryCurationSubmitResult(DiscoveryCurationSubmitStatus.Conflict,
                    UnavailableDocumentIds: missing);
            }

            var known = documents.SelectMany(d => d.DiscoveryResults).ToDictionary(x => x.Id);
            if (InvalidStageRequest(request, known.Keys.ToHashSet(), picks) is { } invalid)
            {
                logger.LogWarning("Supervised discovery stage refused: {Reason}", invalid.Message);
                return invalid;
            }

            // A repeat of a submit that already staged answers with the same items, whatever the reports' state now.
            if (picks.Length > 0 && picks.All(id => known[id].IsStaged))
            {
                return Staged(picks.Select(id => AlreadyStaged(known[id])).ToArray());
            }

            var unavailable = documents.Where(d => d.State != DiscoveryResultsDocumentState.Unprocessed)
                .Select(d => d.Id).ToArray();
            if (unavailable.Length > 0)
            {
                return new DiscoveryCurationSubmitResult(DiscoveryCurationSubmitStatus.Conflict,
                    UnavailableDocumentIds: unavailable);
            }

            if (picks.Length == 0)
            {
                return Staged([]);
            }

            var unclaimed = await discoveryResultsService.TryClaimForProcessing(documentIds, cancellationToken);
            return unclaimed.Count > 0
                ? new DiscoveryCurationSubmitResult(DiscoveryCurationSubmitStatus.Conflict,
                    UnavailableDocumentIds: unclaimed)
                : await StageClaimed(request, documentIds, picks);
        }
        catch (Exception e)
        {
            logger.LogError(e, "Failure staging a supervised discovery submit.");
            return Failed([]);
        }
    }

    public async Task<bool> StageHeldAsync(
        Guid[] documentIds,
        Guid[] picks,
        StagedSubmissionSubmitter submitter,
        IReadOnlyDictionary<Guid, StagedSubmitterNotes> notes,
        CancellationToken cancellationToken)
    {
        // Only reports still held are touched: one already handed back may be under another curator now.
        var documents = (await discoveryResultsService.GetDocuments(documentIds.Distinct().ToArray()))
            .Where(d => d.State == DiscoveryResultsDocumentState.PendingSupervisor)
            .ToArray();
        if (documents.Length == 0)
        {
            return true;
        }

        var results = documents.SelectMany(d => d.DiscoveryResults).ToDictionary(x => x.Id);
        var supported = await SupportedLanguageCodes();
        var indexingContext = SupervisedStagingContext();
        var outcomes = new List<DiscoverySubmitItemOutcome>();
        foreach (var id in picks.Distinct().Where(results.ContainsKey))
        {
            outcomes.Add(results[id].IsStaged
                ? AlreadyStaged(results[id])
                : await StagePick(results[id], submitter, notes.GetValueOrDefault(id), keepAsPodcastAnswer: false,
                    indexingContext, supported));
        }

        if (outcomes.Any(x => x.Message == DiscoverySubmitItemOutcomeMessages.Error))
        {
            return false;
        }

        await discoveryResultsService.MarkStaged(documents.Select(d => d.Id).ToArray(), outcomes);
        return true;
    }

    private static IndexingContext SupervisedStagingContext() => new()
    {
        SkipPodcastDiscovery = false,
        SkipExpensiveYouTubeQueries = false,
        SkipExpensiveSpotifyQueries = false
    };

    /// <summary>
    /// Stages the picks of claimed reports. The client can no longer cancel. On any failure the reports are handed back:
    /// a repeat finds what was already staged by its links, so nothing is staged twice.
    /// </summary>
    private async Task<DiscoveryCurationSubmitResult> StageClaimed(
        DiscoverySubmitRequest request, Guid[] documentIds, Guid[] picks)
    {
        try
        {
            // Read again under the claim: another submit may have staged some of these since the first read.
            var documents = await discoveryResultsService.GetDocuments(documentIds);
            var results = documents.SelectMany(d => d.DiscoveryResults).ToDictionary(x => x.Id);
            var supported = await SupportedLanguageCodes();
            var indexingContext = SupervisedStagingContext();
            var outcomes = new List<DiscoverySubmitItemOutcome>();
            foreach (var id in picks)
            {
                outcomes.Add(results[id].IsStaged
                    ? AlreadyStaged(results[id])
                    : await StagePick(results[id], request.StagingSubmitter!, NotesFor(request, id),
                        KindChoiceFor(request, id) is DiscoveryKindChoice.Continue, indexingContext, supported));
            }

            await discoveryResultsService.MarkStaged(documentIds, outcomes);
            await discoveryResultsService.UpdateDiscoveryInfoContent();
            return Staged(outcomes.ToArray());
        }
        catch
        {
            await ReleaseClaim(documentIds, held: false);
            throw;
        }
    }

    /// <summary>
    /// One pick. The language, identity and kind are decided on the staged item. A "Keep as podcast" answer is saved on
    /// it (#2284).
    /// </summary>
    private async Task<DiscoverySubmitItemOutcome> StagePick(
        DiscoveryResult result,
        StagedSubmissionSubmitter submitter,
        StagedSubmitterNotes? notes,
        bool keepAsPodcastAnswer,
        IndexingContext indexingContext,
        IReadOnlyCollection<string> supportedLanguageCodes)
    {
        try
        {
            if (await IsStoredAgainstRemovedPodcast(result))
            {
                return NeedsCurator(result, "The podcast is removed.");
            }

            Uri[] urls =
            [
                .. new Uri?[] { result.Urls.Spotify, result.Urls.Apple, result.Urls.YouTube }
                    .Where(url => url != null)
                    .Select(url => url!)
            ];
            if (urls.Length == 0)
            {
                return NeedsCurator(result, "The discovery result has no URLs to stage.");
            }

            var staged = await stagedSubmissionService.StageDiscovery(
                result.Id, urls, submitter, indexingContext,
                new SubmitOptions(
                    null,
                    true,
                    CreationSource: EpisodeCreationSource.Discovery,
                    EnforceLanguageGate: true,
                    SupportedLanguageCodes: supportedLanguageCodes,
                    StageOnly: true,
                    SubmitterNotes: notes,
                    KeepAsPodcast: keepAsPodcastAnswer));
            return staged.Kind switch
            {
                StageOutcomeKind.Staged => new DiscoverySubmitItemOutcome(result.Id, null, null,
                    DiscoverySubmitItemOutcomeMessages.Staged, StagedSubmissionId: staged.StagedSubmissionId),
                // Someone else's item holds the link; this submit's notes are not added to it.
                StageOutcomeKind.AlreadyStaged or StageOutcomeKind.StagedByOther => new DiscoverySubmitItemOutcome(
                    result.Id, null, null, DiscoverySubmitItemOutcomeMessages.AlreadyStaged,
                    StagedSubmissionId: staged.StagedSubmissionId),
                StageOutcomeKind.AlreadyInCatalogue => NeedsCurator(result,
                    "The link matches an episode already in the catalogue; nothing was changed."),
                StageOutcomeKind.Rejected => NeedsCurator(result,
                    staged.RejectionMessage ?? "The discovery result could not be staged."),
                _ => new DiscoverySubmitItemOutcome(result.Id, null, null, DiscoverySubmitItemOutcomeMessages.Error,
                    staged.RejectionMessage ?? $"The discovery result could not be staged ({staged.Kind}).")
            };
        }
        catch (AmbiguousPodcastNameException ex)
        {
            return NeedsCurator(result, Describe(ex));
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failure staging discovery-result '{DiscoveryResultId}'.", result.Id);
            return new DiscoverySubmitItemOutcome(result.Id, null, null,
                DiscoverySubmitItemOutcomeMessages.Error, Describe(ex));
        }
    }

    private static DiscoveryCurationSubmitResult? InvalidStageRequest(
        DiscoverySubmitRequest request, ISet<Guid> knownResultIds, Guid[] picks)
    {
        static DiscoveryCurationSubmitResult Invalid(string message, Guid[]? unknown = null) =>
            new(DiscoveryCurationSubmitStatus.InvalidRequest, Message: message, UnknownResultIds: unknown);

        var unknownIds = picks.Where(id => !knownResultIds.Contains(id)).ToArray();
        if (unknownIds.Length > 0)
        {
            return Invalid("Result ids are not in the submitted reports.", unknownIds);
        }

        var suggestionErrors = DiscoverySubjectSuggestionRules.Validate(request.SubjectSuggestions, knownResultIds);
        if (suggestionErrors.Count > 0)
        {
            return Invalid("Invalid subject suggestions: " + string.Join(" ", suggestionErrors));
        }

        var noteErrors = DiscoverySubmitterNotesRules.Validate(request, knownResultIds);
        if (noteErrors.Count > 0)
        {
            return Invalid("Invalid submitter notes: " + string.Join(" ", noteErrors));
        }

        // Notes are kept on staged items only, so notes that would be lost are refused rather than dropped.
        var picked = picks.ToHashSet();
        var unpicked = (request.SubmitterItems ?? []).Select(x => x!.ResultId)
            .Concat((request.SubjectSuggestions ?? []).Select(x => x.ResultId))
            .Where(id => !picked.Contains(id))
            .Distinct()
            .ToArray();
        if (unpicked.Length > 0)
        {
            return Invalid("Notes and subject suggestions are kept only on picked cards; these results were not picked.",
                unpicked);
        }

        return picks.Length == 0 && DiscoverySubmitterNotesRules.Text(request.SubmissionNote) != null
            ? Invalid("submissionNote is kept only on picked cards, and none were picked.")
            : null;
    }

    private static StagedSubmitterNotes? NotesFor(DiscoverySubmitRequest request, Guid resultId)
    {
        var notes = new StagedSubmitterNotes
        {
            SubmissionNote = DiscoverySubmitterNotesRules.Text(request.SubmissionNote),
            Item = DiscoverySubmitterNotesRules.ToStored(request.SubmitterItems)
                ?.FirstOrDefault(x => x.ResultId == resultId),
            SubjectSuggestions = DiscoverySubjectSuggestionRules.ToStored(request.SubjectSuggestions)
                ?.Where(x => x.ResultId == resultId).ToArray() is { Length: > 0 } suggestions
                ? suggestions
                : null
        };
        return notes is { SubmissionNote: null, Item: null, SubjectSuggestions: null } ? null : notes;
    }

    private static DiscoverySubmitItemOutcome AlreadyStaged(DiscoveryResult result) =>
        new(result.Id, null, null, DiscoverySubmitItemOutcomeMessages.AlreadyStaged,
            StagedSubmissionId: result.AcceptedStagedSubmissionId);

    private static DiscoverySubmitItemOutcome NeedsCurator(DiscoveryResult result, string reason) =>
        new(result.Id, null, null, DiscoverySubmitItemOutcomeMessages.NeedsCurator, reason);

    private static DiscoveryCurationSubmitResult Staged(DiscoverySubmitItemOutcome[] outcomes) =>
        new(DiscoveryCurationSubmitStatus.Ok,
            new DiscoverySubmitOutcome(
                "Success",
                outcomes.Any(x => x.Message == DiscoverySubmitItemOutcomeMessages.Error),
                outcomes,
                new RedditPodcastPoster.EntitySearchIndexer.Models.EntitySearchIndexerResponse()));

    /// <summary>
    /// Claims the reports and ingests. Never probes: the caller ran <see cref="PreflightAsync"/> first (on the apply
    /// request), so the queued ingest does not repeat the language / kind / identity lookups (#1415).
    /// </summary>
    private async Task<DiscoveryCurationSubmitResult> IngestAsync(
        DiscoverySubmitRequest request,
        bool held,
        CancellationToken cancellationToken)
    {
        var hadResultIds = request.ResultIds.Length > 0;
        request = WithoutCancelled(request);
        if (hadResultIds && request.ResultIds.Length == 0)
        {
            return AllCancelled();
        }

        var supported = await SupportedLanguageCodes();
        var claimed = false;
        var submitResults = new List<DiscoverySubmitItemOutcome>();
        try
        {

            // Claim every report before any persisting ingestion so a concurrent hold (or another curator) cannot
            // also act on it. All-or-nothing; nothing is submitted when any claim fails.
            // Held reports (supervisor apply) are claimed PendingSupervisor -> Processed; others Unprocessed -> Processed.
            var unclaimed = held
                ? await discoveryResultsService.TryClaimHeldForProcessing(request.DiscoveryResultsDocumentIds,
                    cancellationToken)
                : await discoveryResultsService.TryClaimForProcessing(request.DiscoveryResultsDocumentIds,
                    cancellationToken);
            if (unclaimed.Count > 0)
            {
                logger.LogWarning("Refusing discovery submit: reports not claimable (held, processed or changed): {DocumentIds}.",
                    string.Join(",", unclaimed));
                return new DiscoveryCurationSubmitResult(DiscoveryCurationSubmitStatus.Conflict,
                    UnavailableDocumentIds: unclaimed);
            }

            claimed = true;
            // Claimed: the client can no longer cancel; ingest and bookkeeping run to completion.
            var terminal = CancellationToken.None;

            var discoveryResults = await discoveryResultsService.GetDiscoveryResult(request);
            var rejectedRemoved = new List<Guid>();
            var erroredResults = await IngestResults(discoveryResults, submitResults, rejectedRemoved, request, supported);
            var accepted = request.ResultIds.Except(erroredResults).Except(rejectedRemoved).ToArray();

            await discoveryResultsService.MarkAsProcessed(request.DiscoveryResultsDocumentIds, accepted,
                erroredResults, submitResults);

            var indexed = await searchIndexerService.IndexEpisodes(PodcastEpisodeIds(submitResults), terminal);

            await discoveryResultsService.UpdateDiscoveryInfoContent();

            var outcome = new DiscoverySubmitOutcome(
                "Success",
                erroredResults.Length > 0,
                submitResults,
                indexed);

            return new DiscoveryCurationSubmitResult(DiscoveryCurationSubmitStatus.Ok, outcome);
        }
        catch (Exception e)
        {
            if (claimed && submitResults.Count == 0)
            {
                // Nothing was ingested: hand the reports back so the submit can be retried.
                // Once any episode submit was attempted they stay Processed to avoid double ingestion.
                await ReleaseClaim(request.DiscoveryResultsDocumentIds, held);
            }

            logger.LogError(e, "Failure handling post of {nameofDiscoverySubmitRequest}",
                nameof(DiscoverySubmitRequest));
            return Failed(submitResults);
        }
    }

    public async Task<DiscoveryCurationSubmitResult> RetryItemsAsync(
        DiscoverySubmitRequest request,
        CancellationToken cancellationToken)
    {
        var submitResults = new List<DiscoverySubmitItemOutcome>();
        try
        {
            // Retry acts on items of an already-applied submission: its reports must be Processed (never re-claimed).
            var documents = await discoveryResultsService.GetDocuments(request.DiscoveryResultsDocumentIds);
            var notProcessed = request.DiscoveryResultsDocumentIds
                .Where(id => documents.All(d => d.Id != id || d.State != DiscoveryResultsDocumentState.Processed))
                .ToArray();
            if (notProcessed.Length > 0)
            {
                return new DiscoveryCurationSubmitResult(DiscoveryCurationSubmitStatus.Conflict,
                    UnavailableDocumentIds: notProcessed);
            }

            var hadResultIds = request.ResultIds.Length > 0;
            request = WithoutCancelled(request);
            if (hadResultIds && request.ResultIds.Length == 0)
            {
                return AllCancelled();
            }

            // No probe here: the retry request already ran PreflightAsync before it was queued (#1415).
            var supported = await SupportedLanguageCodes();

            // Ingest has started: the client can no longer cancel it or the bookkeeping that follows.
            var terminal = CancellationToken.None;
            var discoveryResults = await discoveryResultsService.GetDiscoveryResult(request);
            var rejectedRemoved = new List<Guid>();
            var erroredResults = await IngestResults(discoveryResults, submitResults, rejectedRemoved, request, supported);
            var succeeded = submitResults.Select(x => x.DiscoveryItemId).Except(erroredResults)
                .Except(rejectedRemoved).ToArray();
            await discoveryResultsService.UpdateResultStates(request.DiscoveryResultsDocumentIds, succeeded,
                erroredResults, submitResults);

            var indexed = await searchIndexerService.IndexEpisodes(PodcastEpisodeIds(submitResults), terminal);
            return new DiscoveryCurationSubmitResult(DiscoveryCurationSubmitStatus.Ok,
                new DiscoverySubmitOutcome("Success", erroredResults.Length > 0, submitResults, indexed));
        }
        catch (Exception e)
        {
            logger.LogError(e, "Failure retrying discovery results.");
            return Failed(submitResults);
        }
    }

    /// <summary>Podcast episodes only: news reports / TV episodes (with a content kind) are indexed at submit.</summary>
    private static IEnumerable<Guid> PodcastEpisodeIds(IEnumerable<DiscoverySubmitItemOutcome> outcomes) =>
        outcomes.Where(x => x.EpisodeId != null && x.ContentKind == null).Select(x => x.EpisodeId!.Value);

    private static DiscoveryCurationSubmitResult Failed(List<DiscoverySubmitItemOutcome> attempted) =>
        new(DiscoveryCurationSubmitStatus.Failed,
            attempted.Count == 0
                ? null
                : new DiscoverySubmitOutcome("Failure", true, attempted.ToArray(),
                    new RedditPodcastPoster.EntitySearchIndexer.Models.EntitySearchIndexerResponse()));

    /// <summary>Submits each result; per-item exceptions become <c>Error</c> outcomes carrying the reason.</summary>
    private async Task<Guid[]> IngestResults(IEnumerable<DiscoveryResult> discoveryResults,
        List<DiscoverySubmitItemOutcome> submitResults, List<Guid> rejectedRemoved,
        DiscoverySubmitRequest request, IReadOnlyCollection<string> supportedLanguageCodes)
    {
        var indexingContext = new IndexingContext
        {
            SkipPodcastDiscovery = false,
            SkipExpensiveYouTubeQueries = false,
            SkipExpensiveSpotifyQueries = false
        };
        var erroredResults = new List<Guid>();
        foreach (var discoveryResult in discoveryResults)
        {
            if (await IsStoredAgainstRemovedPodcast(discoveryResult))
            {
                rejectedRemoved.Add(discoveryResult.Id);
                logger.LogInformation(
                    "Rejecting discovery-result '{DiscoveryResultId}' because its podcast is removed.",
                    discoveryResult.Id);
                continue;
            }

            logger.LogInformation(
                "Submitting discovery-result '{discoveryResultId}' with indexing-context: {indexingContext}",
                discoveryResult.Id, indexingContext);
            try
            {
                var submitOptions = CreateOptions(request, discoveryResult, supportedLanguageCodes, probe: false);
                if (submitStagingOptions.Value.Enabled)
                {
                    // Flag on: staged documents only, never a catalogue write from this path.
                    submitResults.Add(await StageResult(discoveryResult, request.StagingSubmitter, indexingContext,
                        submitOptions, erroredResults));
                    continue;
                }

                var result = await discoveryUrlSubmitter.Submit(discoveryResult, indexingContext, submitOptions);
                if (result.LanguageHold is { Code: { Length: > 0 } })
                {
                    erroredResults.Add(discoveryResult.Id);
                    submitResults.Add(new DiscoverySubmitItemOutcome(discoveryResult.Id, null, null,
                        "LanguageDecisionRequired"));
                    continue;
                }

                if (result.IdentityHold is { Candidates.Count: > 0 })
                {
                    erroredResults.Add(discoveryResult.Id);
                    submitResults.Add(new DiscoverySubmitItemOutcome(discoveryResult.Id, null, null,
                        "IdentityDecisionRequired"));
                    continue;
                }

                if (request.SelectedPodcastIds?.ContainsKey(discoveryResult.Id) == true &&
                    result.State is DiscoverySubmitResultState.NoUrls or DiscoverySubmitResultState.DifferentPodcasts)
                {
                    // A hold resolve (#1703) that ingested nothing must not stamp the result accepted.
                    erroredResults.Add(discoveryResult.Id);
                    submitResults.Add(new DiscoverySubmitItemOutcome(discoveryResult.Id, null, null,
                        DiscoverySubmitItemOutcomeMessages.Error,
                        $"The chosen podcast could not take the result: {result.State}."));
                    continue;
                }

                if (NothingAdded(result.State) is { } notAdded)
                {
                    // Reported as an error so no page or submission record shows the result as created (#2126).
                    erroredResults.Add(discoveryResult.Id);
                    submitResults.Add(new DiscoverySubmitItemOutcome(discoveryResult.Id, null, null,
                        DiscoverySubmitItemOutcomeMessages.Error, notAdded));
                    continue;
                }

                submitResults.Add(new DiscoverySubmitItemOutcome(discoveryResult.Id,
                    result.Episode?.Id ?? result.PlayableId,
                    result.Episode?.PodcastId ?? result.ParentId,
                    result.State.ToString(),
                    ContentKind: result.ContentKind));
                await IndexDirectly(result.CatalogueSearchSource, result.FilmSearchSource);
            }
            catch (AmbiguousPodcastNameException ex)
            {
                // A shared channel no playlist settles: hold the video for the curator's choice instead of failing
                // (#1703). Stamped AcceptError like the identity decision hold, never accepted.
                erroredResults.Add(discoveryResult.Id);
                submitResults.Add(await HoldAmbiguity(discoveryResult, request, ex));
            }
            catch (Exception ex)
            {
                erroredResults.Add(discoveryResult.Id);
                submitResults.Add(new DiscoverySubmitItemOutcome(discoveryResult.Id, null, null,
                    DiscoverySubmitItemOutcomeMessages.Error, Describe(ex)));
                logger.LogError(ex, "{method} Failure submitting discovery-result '{discoveryResultId}'.",
                    nameof(IngestResults), discoveryResult.Id);
            }
        }

        await RememberKeptEpisodes(submitResults, request);
        return erroredResults.ToArray();
    }

    /// <summary>
    /// "Keep as podcast" is saved onto the episode the accept created or attached to (#2195). A failure is logged and
    /// leaves the accept as it was.
    /// </summary>
    private async Task RememberKeptEpisodes(
        IEnumerable<DiscoverySubmitItemOutcome> outcomes, DiscoverySubmitRequest request)
    {
        foreach (var outcome in outcomes)
        {
            if (outcome is not {EpisodeId: { } episodeId, PodcastId: { } podcastId, ContentKind: null, Error: null} ||
                KindChoiceFor(request, outcome.DiscoveryItemId) is not DiscoveryKindChoice.Continue)
            {
                continue;
            }

            try
            {
                var result = await keepAsPodcast.SetAsync(podcastId, episodeId, true);
                if (result != EpisodeKeepAsPodcastStatus.Accepted)
                {
                    logger.LogWarning("Could not save 'Keep as podcast' on episode '{EpisodeId}': {Status}.",
                        episodeId, result);
                }
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Could not save 'Keep as podcast' on episode '{EpisodeId}'.", episodeId);
            }
        }
    }

    private static string? NothingAdded(DiscoverySubmitResultState state) => state switch
    {
        DiscoverySubmitResultState.NoUrls =>
            "Not added: the result has no Spotify, Apple or YouTube link.",
        DiscoverySubmitResultState.DifferentPodcasts =>
            "Not added: the result's links belong to different podcasts, news organisations or TV shows.",
        _ => null
    };

    /// <summary>
    /// Records the identity hold for an ambiguous result. If the hold cannot be recorded (for example the container is
    /// not provisioned yet) the item falls back to the plain <c>Error</c> outcome it had before holds existed.
    /// </summary>
    private async Task<DiscoverySubmitItemOutcome> HoldAmbiguity(
        DiscoveryResult discoveryResult, DiscoverySubmitRequest request, AmbiguousPodcastNameException ambiguity)
    {
        try
        {
            await identityHoldRecorder.RecordAsync(
                request.DiscoveryResultsDocumentIds, discoveryResult, ambiguity, CancellationToken.None);
            return new DiscoverySubmitItemOutcome(discoveryResult.Id, null, null,
                DiscoverySubmitItemOutcomeMessages.IdentityHoldOpen);
        }
        catch (Exception ex)
        {
            logger.LogError(ex,
                "{method} Failure recording the identity hold for discovery-result '{discoveryResultId}'.",
                nameof(IngestResults), discoveryResult.Id);
            return new DiscoverySubmitItemOutcome(discoveryResult.Id, null, null,
                DiscoverySubmitItemOutcomeMessages.Error, Describe(ambiguity));
        }
    }

    /// <summary>
    /// A news report / TV episode or a film is not in the episodes container: index its document directly. Shared by the
    /// flag-off ingest and the staging Immediate branch so both index the same way.
    /// </summary>
    private async Task IndexDirectly(CatalogueSearchSource? searchSource, Film? film)
    {
        if (searchSource != null)
        {
            await CatalogueSubmitSearchIndexing.IndexAsync(playableSearch, searchSource, logger,
                CancellationToken.None);
            await d1Push.PlayableAsync(searchSource);
        }

        if (film != null)
        {
            await CatalogueSubmitSearchIndexing.IndexFilmAsync(playableSearch, film, logger,
                CancellationToken.None);
            await d1Push.FilmAsync(film);
        }
    }

    /// <summary>
    /// Stages one discovery result: every Spotify / Apple / YouTube URL on one staged document, the discovery result id
    /// kept. The item outcome is <c>Staged</c> with the staged id, so the discovery UI can link to Resume. A result
    /// whose URLs an active staged item already holds links to that item instead of staging a second one.
    /// </summary>
    private async Task<DiscoverySubmitItemOutcome> StageResult(
        DiscoveryResult discoveryResult,
        StagedSubmissionSubmitter? submitter,
        IndexingContext indexingContext,
        SubmitOptions submitOptions,
        List<Guid> erroredResults)
    {
        if (submitter == null)
        {
            // Flag on but nobody to attribute the staged document to: an error, never an immediate ingest.
            erroredResults.Add(discoveryResult.Id);
            return new DiscoverySubmitItemOutcome(discoveryResult.Id, null, null,
                DiscoverySubmitItemOutcomeMessages.Error, "Staging needs the submitting curator's subject.");
        }

        Uri[] urls =
        [
            .. new Uri?[] { discoveryResult.Urls.Spotify, discoveryResult.Urls.Apple, discoveryResult.Urls.YouTube }
                .Where(url => url != null)
                .Select(url => url!)
        ];
        if (urls.Length == 0)
        {
            erroredResults.Add(discoveryResult.Id);
            return new DiscoverySubmitItemOutcome(discoveryResult.Id, null, null,
                DiscoverySubmitItemOutcomeMessages.Error, "The discovery result has no URLs to stage.");
        }

        var staged = await stagedSubmissionService.StageDiscovery(
            discoveryResult.Id, urls, submitter, indexingContext, submitOptions with
            {
                CreationSource = EpisodeCreationSource.Discovery
            });
        switch (staged.Kind)
        {
            case StageOutcomeKind.Staged or StageOutcomeKind.AlreadyStaged or StageOutcomeKind.StagedByOther:
                return new DiscoverySubmitItemOutcome(discoveryResult.Id, null, null,
                    DiscoverySubmitItemOutcomeMessages.Staged, StagedSubmissionId: staged.StagedSubmissionId);
            case StageOutcomeKind.Immediate when staged.ImmediateResult is { } immediate:
                // Enrich, already-exists or removed: no plan to stage, so the submit ran as it does today. Record the
                // parent and index a news report / TV episode / film directly, exactly as the flag-off ingest does (#1803).
                if (ImmediateRefusal(discoveryResult, immediate) is { } refusal)
                {
                    erroredResults.Add(discoveryResult.Id);
                    return new DiscoverySubmitItemOutcome(discoveryResult.Id, null, null,
                        DiscoverySubmitItemOutcomeMessages.Error, refusal);
                }

                // The same state names as the flag-off ingest (#1821). A state the adaptor cannot name (for example a
                // removed podcast) throws, which the ingest loop records as an Error outcome, as it does flag-off.
                var state = submitResultAdaptor.ToDiscoverySubmitResultState(immediate);
                await IndexDirectly(immediate.CatalogueSearchSource, immediate.FilmSearchSource);
                return new DiscoverySubmitItemOutcome(discoveryResult.Id,
                    immediate.Episode?.Id ?? immediate.PlayableId,
                    immediate.Episode?.PodcastId ?? immediate.CatalogueSearchSource?.Parent.Id,
                    state.ToString(),
                    ContentKind: immediate.ContentKind);
            default:
                erroredResults.Add(discoveryResult.Id);
                return new DiscoverySubmitItemOutcome(discoveryResult.Id, null, null,
                    DiscoverySubmitItemOutcomeMessages.Error,
                    staged.RejectionMessage ?? $"The discovery result could not be staged ({staged.Kind}).");
        }
    }

    /// <summary>
    /// Why a persisting submit on the Immediate branch wrote nothing, or null when it did not refuse. The flag-off
    /// ingest throws for these (<c>DiscoveryUrlSubmitter</c>), which becomes an Error outcome; the staging Immediate
    /// branch gets them as flags on the result, so it reports the same Error instead of a success (#1821). A service-link
    /// conflict hold cannot come from discovery (it never asks for one) and is guarded all the same.
    /// </summary>
    private static string? ImmediateRefusal(DiscoveryResult discoveryResult, SubmitResult immediate)
    {
        if (immediate.NameRedirectRefusal is { } redirectRefusal)
        {
            return redirectRefusal.IsRetryable
                ? $"Discovery-result '{discoveryResult.Id}' could not be created (retryable, retry shortly): {redirectRefusal.Message}"
                : $"Discovery-result '{discoveryResult.Id}' could not be created (not retryable until the name or the stale redirect is changed): {redirectRefusal.Message}";
        }

        if (immediate.Rejected)
        {
            return immediate.RejectionMessage ??
                   $"Discovery-result '{discoveryResult.Id}': the URL is not accepted for submit.";
        }

        if (immediate.RequiresCurator)
        {
            return $"Discovery-result '{discoveryResult.Id}' needs a curator to confirm it.";
        }

        return immediate.ServiceLinkConflict != null
            ? $"Discovery-result '{discoveryResult.Id}' holds on a service-link conflict with episode '{immediate.ServiceLinkConflict.EpisodeId}'; nothing was written."
            : null;
    }

    /// <summary>
    /// Reads each item and detects language, kind suggestions, and identity without persisting.
    /// Language is asked first, then a suggest-only kind hint (#1200), then identity.
    /// Nothing is claimed or created while a gate is outstanding.
    /// </summary>
    private async Task<DiscoveryCurationSubmitResult?> PreflightLanguages(
        DiscoverySubmitRequest request,
        IReadOnlyCollection<string> supportedLanguageCodes)
    {
        var pendingResults = discoveryResultsService.GetDiscoveryResult(request);
        var discoveryResults = pendingResults is null ? [] : await pendingResults ?? [];
        var holds = new List<CatalogueLanguageHold>();
        // One probe per item: it reports the language hold and the identity hold together (the probe continues past
        // the language gate), so the identity pass below reuses it instead of repeating the catalogue lookups (#1415).
        var probes = new Dictionary<Guid, DiscoverySubmitResult?>();
        // Language / identity probe only — skip expensive Spotify/YouTube walks so preflight does not
        // double the wall-clock of the real ingest (and blow edge timeouts before the 200 is sent).
        var indexingContext = new IndexingContext
        {
            SkipPodcastDiscovery = false,
            SkipExpensiveYouTubeQueries = true,
            SkipExpensiveSpotifyQueries = true
        };
        foreach (var discoveryResult in discoveryResults)
        {
            if (await IsStoredAgainstRemovedPodcast(discoveryResult))
            {
                continue;
            }

            try
            {
                var probed = await discoveryUrlSubmitter.Submit(
                    discoveryResult,
                    indexingContext,
                    CreateOptions(request, discoveryResult, supportedLanguageCodes, probe: true));
                probes[discoveryResult.Id] = probed;
                if (probed?.LanguageHold is { Code: { Length: > 0 } } hold)
                {
                    holds.Add(hold with { DiscoveryItemId = discoveryResult.Id });
                }
            }
            catch (Exception ex)
            {
                probes[discoveryResult.Id] = null;
                logger.LogWarning(ex,
                    "Language probe failed for discovery-result '{DiscoveryResultId}'; the create call records the error.",
                    discoveryResult.Id);
            }
        }

        if (holds.Count > 0)
        {
            return new DiscoveryCurationSubmitResult(
                DiscoveryCurationSubmitStatus.LanguageDecisionRequired,
                new DiscoverySubmitOutcome(
                    "LanguageDecisionRequired",
                    false,
                    [],
                    new RedditPodcastPoster.EntitySearchIndexer.Models.EntitySearchIndexerResponse(),
                    holds));
        }

        var invalidKindSelects = new List<Guid>();
        // #1909: a select that attaches to an existing film holding a different Spotify / Apple link is refused here, with
        // the conflicting link, before anything is claimed (Move to film, #1522, answers 409 the same way).
        var filmLinkConflicts = discoveryResults
            .Select(result => (result.Id, Conflict: probes.GetValueOrDefault(result.Id)?.FilmServiceLinkConflict))
            .Where(x => x.Conflict != null)
            .ToArray();
        if (filmLinkConflicts.Length > 0)
        {
            return new DiscoveryCurationSubmitResult(
                DiscoveryCurationSubmitStatus.KindTargetConflict,
                new DiscoverySubmitOutcome(
                    "KindTargetConflict: the film already holds a different link; nothing was attached.",
                    true,
                    filmLinkConflicts.Select(x => new DiscoverySubmitItemOutcome(
                        x.Id,
                        null,
                        null,
                        "KindTargetConflict",
                        x.Conflict?.Message)).ToArray(),
                    new RedditPodcastPoster.EntitySearchIndexer.Models.EntitySearchIndexerResponse(),
                    Conflict: DiscoverySubmitConflicts.KindTargetConflict));
        }

        var kindHolds = new List<DiscoveryKindHold>();
        var keptAsPodcast = new List<DiscoveryResult>();
        foreach (var discoveryResult in discoveryResults)
        {
            if (await IsStoredAgainstRemovedPodcast(discoveryResult))
            {
                continue;
            }

            if (KindChoiceFor(request, discoveryResult.Id) is DiscoveryKindChoice.Select)
            {
                var url = discoveryResult.Urls.Spotify ?? discoveryResult.Urls.Apple ?? discoveryResult.Urls.YouTube;
                string? selectedKindKey = null;
                if (request.SelectedKindKeys != null &&
                    request.SelectedKindKeys.TryGetValue(discoveryResult.Id, out var kindKey))
                {
                    selectedKindKey = kindKey;
                }

                if (url == null || SubmitContentClassifier.FromDiscovery(url, selectedKindKey) == null)
                {
                    invalidKindSelects.Add(discoveryResult.Id);
                }

                continue;
            }

            if (KindChoiceFor(request, discoveryResult.Id) is DiscoveryKindChoice.Continue)
            {
                keptAsPodcast.Add(discoveryResult);
                continue;
            }

            try
            {
                var suggestion = await discoveryKindSuggester.SuggestAsync(discoveryResult);
                if (suggestion is { Candidates.Count: > 0 })
                {
                    kindHolds.Add(suggestion with { DiscoveryItemId = discoveryResult.Id });
                }
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex,
                    "Kind suggestion failed for discovery-result '{DiscoveryResultId}'; continuing without a hint.",
                    discoveryResult.Id);
            }
        }

        if (invalidKindSelects.Count > 0)
        {
            return new DiscoveryCurationSubmitResult(
                DiscoveryCurationSubmitStatus.InvalidKindDecision,
                new DiscoverySubmitOutcome(
                    "InvalidKindDecision: select requires a recognised selectedKindKeys entry; the item was not created as a podcast.",
                    true,
                    invalidKindSelects.Select(id => new DiscoverySubmitItemOutcome(
                        id,
                        null,
                        null,
                        "select requires a recognised selectedKindKeys entry.")).ToArray(),
                    new RedditPodcastPoster.EntitySearchIndexer.Models.EntitySearchIndexerResponse()));
        }

        if (kindHolds.Count > 0)
        {
            return new DiscoveryCurationSubmitResult(
                DiscoveryCurationSubmitStatus.KindDecisionRequired,
                new DiscoverySubmitOutcome(
                    "KindDecisionRequired",
                    false,
                    [],
                    new RedditPodcastPoster.EntitySearchIndexer.Models.EntitySearchIndexerResponse(),
                    KindDecisionsRequired: kindHolds));
        }

        var identityHolds = new List<CatalogueIdentityHold>();
        foreach (var discoveryResult in discoveryResults)
        {
            // The language pass already probed this item with the same options; a failed probe is not repeated
            // (the create call records the error), and an item stored against a removed podcast was never probed.
            if (probes.GetValueOrDefault(discoveryResult.Id)?.IdentityHold is { Candidates.Count: > 0 } identityHold)
            {
                identityHolds.Add(identityHold with { DiscoveryItemId = discoveryResult.Id });
            }
        }

        if (identityHolds.Count > 0)
        {
            return new DiscoveryCurationSubmitResult(
                DiscoveryCurationSubmitStatus.IdentityDecisionRequired,
                new DiscoverySubmitOutcome(
                    "IdentityDecisionRequired",
                    false,
                    [],
                    new RedditPodcastPoster.EntitySearchIndexer.Models.EntitySearchIndexerResponse(),
                    IdentityDecisionsRequired: identityHolds));
        }

        // #1938: only once nothing holds the submit, so a "Keep as podcast" that goes nowhere is not remembered.
        foreach (var discoveryResult in keptAsPodcast)
        {
            await RememberKeptAsPodcast(discoveryResult);
        }

        return null;
    }

    /// <summary>
    /// The staging preflight asks nothing, so only the answers already given are remembered. A failure is logged and
    /// never stops the submit.
    /// </summary>
    private async Task RememberDeclinedFilms(DiscoverySubmitRequest request)
    {
        if (!request.ResultIds.Any(id => KindChoiceFor(request, id) is DiscoveryKindChoice.Continue))
        {
            return;
        }

        try
        {
            foreach (var discoveryResult in await discoveryResultsService.GetDiscoveryResult(request))
            {
                if (KindChoiceFor(request, discoveryResult.Id) is DiscoveryKindChoice.Continue &&
                    !await IsStoredAgainstRemovedPodcast(discoveryResult))
                {
                    await RememberKeptAsPodcast(discoveryResult);
                }
            }
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Could not remember 'Keep as podcast' answers; continuing.");
        }
    }

    private async Task RememberKeptAsPodcast(DiscoveryResult discoveryResult)
    {
        try
        {
            await discoveryKindSuggester.RememberKeptAsPodcastAsync(discoveryResult);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex,
                "Could not remember 'Keep as podcast' for discovery-result '{DiscoveryResultId}'; continuing.",
                discoveryResult.Id);
        }
    }

    private static DiscoveryKindChoice KindChoiceFor(DiscoverySubmitRequest request, Guid resultId)
    {
        if (request.KindDecisions != null &&
            request.KindDecisions.TryGetValue(resultId, out var raw))
        {
            return DiscoveryKindChoices.Parse(raw);
        }

        return DiscoveryKindChoice.Unset;
    }

    private static DiscoverySubmitRequest WithoutCancelled(DiscoverySubmitRequest request)
    {
        var cancelled = new HashSet<Guid>();
        if (request.LanguageDecisions is { Count: > 0 })
        {
            foreach (var pair in request.LanguageDecisions
                         .Where(x => CatalogueLanguageChoices.Parse(x.Value) == CatalogueLanguageChoice.Cancel))
            {
                cancelled.Add(pair.Key);
            }
        }

        if (request.IdentityDecisions is { Count: > 0 })
        {
            foreach (var pair in request.IdentityDecisions
                         .Where(x => CatalogueIdentityChoices.Parse(x.Value) == CatalogueIdentityChoice.Cancel))
            {
                cancelled.Add(pair.Key);
            }
        }

        if (request.KindDecisions is { Count: > 0 })
        {
            foreach (var pair in request.KindDecisions
                         .Where(x => DiscoveryKindChoices.Parse(x.Value) == DiscoveryKindChoice.Cancel))
            {
                cancelled.Add(pair.Key);
            }
        }

        if (cancelled.Count == 0)
        {
            return request;
        }

        return new DiscoverySubmitRequest
        {
            DiscoveryResultsDocumentIds = request.DiscoveryResultsDocumentIds,
            ResultIds = request.ResultIds.Where(id => !cancelled.Contains(id)).ToArray(),
            LanguageDecisions = request.LanguageDecisions,
            IdentityDecisions = request.IdentityDecisions,
            SelectedIdentityKeys = request.SelectedIdentityKeys,
            KindDecisions = request.KindDecisions,
            SelectedKindKeys = request.SelectedKindKeys,
            SelectedPodcastIds = request.SelectedPodcastIds,
            StagingSubmitter = request.StagingSubmitter
        };
    }

    private static SubmitOptions CreateOptions(
        DiscoverySubmitRequest request,
        DiscoveryResult discoveryResult,
        IReadOnlyCollection<string> supportedLanguageCodes,
        bool probe)
    {
        var resultId = discoveryResult.Id;
        var choice = CatalogueLanguageChoice.Unset;
        if (request.LanguageDecisions != null &&
            request.LanguageDecisions.TryGetValue(resultId, out var raw))
        {
            choice = CatalogueLanguageChoices.Parse(raw);
        }

        var identityChoice = CatalogueIdentityChoice.Unset;
        string? selectedKey = null;
        if (request.IdentityDecisions != null &&
            request.IdentityDecisions.TryGetValue(resultId, out var identityRaw))
        {
            identityChoice = CatalogueIdentityChoices.Parse(identityRaw);
        }

        if (request.SelectedIdentityKeys != null &&
            request.SelectedIdentityKeys.TryGetValue(resultId, out var key))
        {
            selectedKey = key;
        }

        var kindChoice = KindChoiceFor(request, resultId);
        string? selectedKindKey = null;
        if (request.SelectedKindKeys != null &&
            request.SelectedKindKeys.TryGetValue(resultId, out var kindKey))
        {
            selectedKindKey = kindKey;
        }

        DiscoveryKindApplication? kindApplication = null;
        if (kindChoice == DiscoveryKindChoice.Select)
        {
            var url = discoveryResult.Urls.Spotify ?? discoveryResult.Urls.Apple ?? discoveryResult.Urls.YouTube;
            if (url != null)
            {
                kindApplication = SubmitContentClassifier.FromDiscovery(url, selectedKindKey);
            }

            if (!probe && kindApplication == null)
            {
                throw new InvalidOperationException(
                    $"select for discovery-result '{resultId}' requires a recognised selectedKindKeys entry.");
            }
        }

        if (kindApplication?.SelectedIdentityKey is { Length: > 0 } kindIdentityKey &&
            identityChoice == CatalogueIdentityChoice.Unset)
        {
            identityChoice = kindApplication.IdentityChoice;
            selectedKey = kindIdentityKey;
        }

        // The curator's answer to a discovery identity hold: it only settles an ambiguous shared channel (#1703).
        Guid? chosenPodcastId = request.SelectedPodcastIds != null &&
                                request.SelectedPodcastIds.TryGetValue(resultId, out var chosen)
            ? chosen
            : null;

        return new SubmitOptions(
            chosenPodcastId,
            true,
            PersistToDatabase: !probe,
            CreationSource: EpisodeCreationSource.Discovery,
            ClassificationSignals: kindApplication?.Signals,
            Parent: kindApplication?.Parent,
            EnforceLanguageGate: true,
            SupportedLanguageCodes: supportedLanguageCodes,
            LanguageChoice: choice,
            LanguageProbe: probe,
            IdentityChoice: identityChoice,
            SelectedIdentityKey: selectedKey,
            KindChoice: kindChoice,
            SelectedKindKey: selectedKindKey,
            TargetFilmId: kindApplication?.TargetFilmId,
            TargetNewsOrganisationId: kindApplication?.TargetNewsOrganisationId,
            TargetNewsReportId: kindApplication?.TargetNewsReportId,
            KeepAsPodcast: kindChoice == DiscoveryKindChoice.Continue);
    }

    private Task<IReadOnlyCollection<string>> SupportedLanguageCodes() =>
        SupportedLanguageCodeSource.Load(lookupRepository);

    /// <summary>
    /// True when the podcast that owns this stored result is removed. A live playlist-scoped show counts only when
    /// the video is in its playlist, so a removed channel-wide outlet still rejects its own episodes. URL resolution
    /// of a missing video stays on the ban command; save only refuses what the queue already records.
    /// </summary>
    private async Task<bool> IsStoredAgainstRemovedPodcast(DiscoveryResult result)
    {
        var candidates = new List<Podcast>();
        if (result.MatchingPodcastIds is { Length: > 0 } ids)
        {
            candidates.AddRange(await podcastRepository.GetAllBy(x => Enumerable.Contains(ids, x.Id)).ToListAsync());
        }

        var channel = result.YouTubeChannelId;
        if (!string.IsNullOrWhiteSpace(channel))
        {
            candidates.AddRange(await podcastRepository
                .GetAllBy(PodcastCosmosFilters.HoldsYouTubeChannel(channel)).ToListAsync());
        }

        var spotify = result.SpotifyId;
        if (!string.IsNullOrWhiteSpace(spotify))
        {
            candidates.AddRange(await podcastRepository.GetAllBy(x => x.SpotifyId == spotify).ToListAsync());
        }

        if (result.AppleId is { } apple)
        {
            candidates.AddRange(await podcastRepository.GetAllBy(x => x.AppleId == apple).ToListAsync());
        }

        var owners = new List<Podcast>();
        foreach (var podcast in candidates.DistinctBy(x => x.Id))
        {
            // Playlist that scopes *this* channel (#1615): never the main playlist for an additional channel.
            var playlistId = !string.IsNullOrWhiteSpace(channel)
                ? CatalogueParentYouTubeChannels.Of(podcast).PlaylistIdOn(channel)
                : podcast.YouTubePlaylistId;
            if (string.IsNullOrEmpty(playlistId) || podcast.IsRemoved() ||
                await VideoIsInPlaylist(result, podcast, channel))
            {
                owners.Add(podcast);
            }
        }

        return PodcastShowOwnership.RemovedShowSuppresses(owners);
    }

    private async Task<bool> VideoIsInPlaylist(DiscoveryResult result, Podcast podcast, string? youTubeChannelId)
    {
        if (result.Urls.YouTube is not { } url)
        {
            return false;
        }

        return await podcastService.IsVideoInPodcastPlaylist(
            podcast, url, new IndexingContext(), youTubeChannelId) == true;
    }

    private static string Describe(Exception ex)
    {
        var text = $"{ex.GetType().Name}: {ex.Message}";
        return text.Length <= 500 ? text : text[..500];
    }

    private async Task ReleaseClaim(Guid[] documentIds, bool held)
    {
        try
        {
            // A supervisor apply hands held reports back to PendingSupervisor; a curator submit back to Unprocessed.
            if (held)
            {
                await discoveryResultsService.ReleaseHeldClaim(documentIds);
            }
            else
            {
                await discoveryResultsService.ReleaseClaim(documentIds);
            }
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failure releasing claimed discovery reports: {DocumentIds}.", string.Join(",", documentIds));
        }
    }
}
