using Microsoft.Extensions.Logging;
using RedditPodcastPoster.Episodes.Logging;
using RedditPodcastPoster.Models.Episodes;
using RedditPodcastPoster.Models.Podcasts;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using RedditPodcastPoster.PodcastServices.Abstractions.Heroes;
using RedditPodcastPoster.UrlSubmission.Categorisation;
using RedditPodcastPoster.UrlSubmission.Factories;
using RedditPodcastPoster.UrlSubmission.Languages;
using RedditPodcastPoster.UrlSubmission.Models;
using RedditPodcastPoster.UrlSubmission.Planning;

namespace RedditPodcastPoster.UrlSubmission.Processors;

public class CategorisedItemProcessor(
    IPodcastProcessor podcastProcessor,
    IPodcastRepository podcastRepository,
    IEpisodeRepository episodeRepository,
    IPodcastAndEpisodeFactory podcastAndEpisodeFactory,
    IHeroEpisodePromoter heroEpisodePromoter,
    ILogger<CategorisedItem> logger,
    ILogger<HeroAutoPromote> heroLogger,
    ICatalogueLanguageGate? languageGate = null,
    ICatalogueKindSubmitter? catalogueKindSubmitter = null,
    IServiceLinkConflictGate? serviceLinkConflictGate = null) : ICategorisedItemProcessor
{
    public async Task<SubmitResult> ProcessCategorisedItem(CategorisedItem categorisedItem, SubmitOptions submitOptions)
    {
        if (submitOptions.LanguageChoice == CatalogueLanguageChoice.Cancel)
        {
            return LanguageHold(new CatalogueLanguageHold(string.Empty, string.Empty, []));
        }

        if (submitOptions.ServiceLinkConflict == ServiceLinkConflictChoice.Cancel)
        {
            // #1483: the curator cancelled a service-link conflict prompt, so nothing is written on any path (new
            // podcast, catalogue kind or existing podcast), even if the conflict has gone since the prompt.
            logger.LogInformation(
                "Service-link conflict answered cancel for podcast '{PodcastId}': nothing written.",
                categorisedItem.MatchingPodcast?.Id);
            return new SubmitResult(SubmitResultState.None, SubmitResultState.None);
        }

        if (languageGate == null && (submitOptions.EnforceLanguageGate || submitOptions.LanguageProbe))
        {
            throw new InvalidOperationException("Language gate is not configured.");
        }

        if (catalogueKindSubmitter != null)
        {
            var kindResult = await catalogueKindSubmitter.TrySubmit(categorisedItem, submitOptions);
            if (kindResult != null)
            {
                return kindResult;
            }
        }

        void LogSubmitEpisodeState(SubmitResult submitResult)
        {
            if (submitResult.EpisodeResult is not (SubmitResultState.Created or SubmitResultState.Enriched))
            {
                return;
            }

            if (submitResult.Episode == null)
            {
                logger.LogError(
                    "ProcessCategorisedItem produced episode state '{EpisodeResult}' but no episode instance. Authority: '{Authority}', MatchingPodcastId: '{MatchingPodcastId}', PersistToDatabase: {PersistToDatabase}. Result: {SubmitResult}.",
                    submitResult.EpisodeResult,
                    categorisedItem.Authority,
                    categorisedItem.MatchingPodcast?.Id,
                    submitOptions.PersistToDatabase,
                    submitResult);
            }
            else
            {
                logger.LogInformation(
                    "ProcessCategorisedItem produced episode state '{EpisodeResult}' with episode id '{EpisodeId}'. Authority: '{Authority}', MatchingPodcastId: '{MatchingPodcastId}', PersistToDatabase: {PersistToDatabase}.",
                    submitResult.EpisodeResult,
                    submitResult.Episode.Id,
                    categorisedItem.Authority,
                    categorisedItem.MatchingPodcast?.Id,
                    submitOptions.PersistToDatabase);
            }
        }

        SubmitResult submitResult;
        if (categorisedItem.MatchingPodcast != null)
        {
            // #1892: refuse first, before any language or service-link question, and in probe mode too.
            if (podcastProcessor.RefuseMobileVersionCreate(categorisedItem) is { } mobileRefusal)
            {
                logger.LogWarning("{Prefix} podcast '{PodcastName}', title '{EpisodeTitle}'.",
                    MobileVersionSubmitRefusal.LogPrefix, categorisedItem.MatchingPodcast.Name,
                    MobileVersionSubmitRefusal.YouTubeTitleOf(categorisedItem));
                return mobileRefusal;
            }

            var admission = CatalogueLanguageAdmission.Proceed();
            if (submitOptions.EnforceLanguageGate)
            {
                admission = await Admit(categorisedItem, creatingNewParent: false, submitOptions);
                if (admission.Hold)
                {
                    return LanguageHold(admission.Prompt!);
                }

                if (submitOptions.LanguageProbe)
                {
                    return Probe(admission);
                }
            }
            else if (submitOptions.LanguageProbe)
            {
                return Probe(admission);
            }

            Episode? splitOffEpisode = null;
            var saveSplitOff = false;
            if (serviceLinkConflictGate != null)
            {
                var conflict = serviceLinkConflictGate.Evaluate(categorisedItem, submitOptions);
                switch (conflict.Kind)
                {
                    case ServiceLinkConflictOutcomeKind.Hold:
                        return new SubmitResult(
                            SubmitResultState.None,
                            SubmitResultState.None,
                            Podcast: categorisedItem.MatchingPodcast,
                            ServiceLinkConflict: conflict.Hold);
                    case ServiceLinkConflictOutcomeKind.Cancelled:
                        return new SubmitResult(SubmitResultState.None, SubmitResultState.None);
                    case ServiceLinkConflictOutcomeKind.Overwritten:
                        categorisedItem = categorisedItem with { MatchingEpisode = conflict.Episode };
                        splitOffEpisode = conflict.SplitOff;
                        saveSplitOff = conflict.SaveSplitOff;
                        break;
                }
            }

            submitResult = await podcastProcessor.AddEpisodeToExistingPodcast(categorisedItem);
            if (submitResult.Rejected)
            {
                // #1892: refused before any write; nothing is planned or saved.
                return submitResult;
            }

            if (splitOffEpisode != null)
            {
                // The stored episode has lost its old links to the split-off, so it is saved even if the submitted
                // links happened to add nothing else.
                submitResult = submitResult with
                {
                    EpisodeResult = SubmitResultState.Enriched,
                    SplitOffEpisode = splitOffEpisode
                };
            }

            var plan = SubmitPlan.Of(
                // Saved first: if the stored episode's save then fails, its old links exist twice, never zero times.
                // A reused split-off that gained no link is not saved again, so curator edits to it are kept (#1482).
                splitOffEpisode != null && saveSplitOff ? new SubmitPlanSaveEpisode(splitOffEpisode) : null,
                submitResult is { PodcastResult: SubmitResultState.Enriched }
                    ? new SubmitPlanSavePodcast(categorisedItem.MatchingPodcast)
                    : null,
                submitResult is
                    { Episode: not null, EpisodeResult: SubmitResultState.Created or SubmitResultState.Enriched }
                    ? new SubmitPlanSaveEpisode(submitResult.Episode)
                    : null);
            if (CommitsWrites(submitOptions))
            {
                await Committer.Commit(plan);
            }
            else
            {
                submitResult = WithPlanWhenPlanOnly(submitResult, plan, submitOptions);
                logger.LogWarning("Bypassing persisting podcast.");
            }
        }
        else
        {
            if (MobileVersionSubmitRefusal.Applies(categorisedItem))
            {
                // #1892: a 📱 mobile-version title never creates a podcast or episode.
                logger.LogWarning("{Prefix} no podcast matches; title '{EpisodeTitle}'.",
                    MobileVersionSubmitRefusal.LogPrefix, MobileVersionSubmitRefusal.YouTubeTitleOf(categorisedItem));
                return MobileVersionSubmitRefusal.Refuse(categorisedItem);
            }

            var admission = CatalogueLanguageAdmission.Proceed();
            if (submitOptions.EnforceLanguageGate)
            {
                admission = await Admit(categorisedItem, creatingNewParent: true, submitOptions);
                if (admission.Hold)
                {
                    return LanguageHold(admission.Prompt!);
                }

                if (submitOptions.LanguageProbe)
                {
                    return Probe(admission);
                }
            }
            else if (submitOptions.LanguageProbe)
            {
                return Probe(admission);
            }

            Func<CategorisedItem, string?, string?, Task<CreatePodcastWithEpisodeResponse>> create =
                submitOptions.Preview
                    ? podcastAndEpisodeFactory.PreviewPodcastWithEpisode
                    : podcastAndEpisodeFactory.CreatePodcastWithEpisode;
            var result = await create(categorisedItem, submitOptions.PodcastName, admission.LanguageCode);
            submitResult = new SubmitResult(SubmitResultState.Created,
                SubmitResultState.Created,
                result.SubmitEpisodeDetails,
                result.NewEpisode,
                result.NewPodcast,
                DefaultLanguageFromDetection: admission.SetsDefaultLanguage);
            var plan = SubmitPlan.Of(
                new SubmitPlanSavePodcast(result.NewPodcast),
                new SubmitPlanSaveEpisode(result.NewEpisode));
            if (CommitsWrites(submitOptions))
            {
                await Committer.Commit(plan);
            }
            else
            {
                submitResult = WithPlanWhenPlanOnly(submitResult, plan, submitOptions);
                logger.LogWarning("Bypassing persisting new-podcast.");
            }
        }

        var podcast = submitResult.Podcast ?? categorisedItem.MatchingPodcast;

        if (submitResult is { EpisodeResult: SubmitResultState.Created, Episode: not null })
        {
            var podcastId = submitResult.Episode.PodcastId != Guid.Empty
                ? submitResult.Episode.PodcastId
                : podcast?.Id ?? Guid.Empty;
            EpisodeCreationLogger.LogCreated(
                logger,
                submitResult.Episode,
                podcastId,
                submitOptions.CreationSource,
                categorisedItem.Authority,
                caller: "CategorisedItemProcessor.ProcessCategorisedItem");

            if (CommitsWrites(submitOptions) && podcast != null)
            {
                await PromoteCreatedEpisodeIfEligible(
                    podcast,
                    submitResult.Episode,
                    submitOptions.CreationSource);
            }
        }
        else if (podcast is { AlwaysPromoteAsHero: true })
        {
            HeroAutoPromoteLogger.LogSkipped(
                heroLogger,
                HeroAutoPromoteSkipReason.NotCreated,
                submitOptions.CreationSource,
                submitResult.Episode?.Id ?? Guid.Empty,
                podcast.Id,
                podcast.AlwaysPromoteAsHero,
                release: submitResult.Episode?.ReleaseUtc,
                episodeResult: submitResult.EpisodeResult.ToString());
        }

        LogSubmitEpisodeState(submitResult);
        return submitResult;
    }

    /// <summary>The plan for this submit's writes is committed now (today's immediate path).</summary>
    private static bool CommitsWrites(SubmitOptions submitOptions) =>
        submitOptions.PersistToDatabase && !submitOptions.PlanOnly;

    private static SubmitResult WithPlanWhenPlanOnly(SubmitResult submitResult, SubmitPlan plan, SubmitOptions submitOptions) =>
        submitOptions is { PersistToDatabase: true, PlanOnly: true } ? submitResult with { Plan = plan } : submitResult;

    /// <summary>Commits through the same repositories this processor was given (see <see cref="SubmitPlanCommitter"/>).</summary>
    private SubmitPlanCommitter Committer => _committer ??= new SubmitPlanCommitter(podcastRepository, episodeRepository);

    private SubmitPlanCommitter? _committer;

    private Task<CatalogueLanguageAdmission> Admit(
        CategorisedItem categorisedItem,
        bool creatingNewParent,
        SubmitOptions submitOptions) =>
        languageGate!.Evaluate(
            CatalogueLanguageTextReader.FromCategorisedItem(
                categorisedItem,
                submitOptions.PodcastName,
                creatingNewParent ? null : categorisedItem.MatchingPodcast),
            creatingNewParent,
            submitOptions);

    private static SubmitResult LanguageHold(CatalogueLanguageHold hold) =>
        new(SubmitResultState.None, SubmitResultState.None, LanguageHold: hold);

    private static SubmitResult Probe(CatalogueLanguageAdmission admission) =>
        new(
            SubmitResultState.None,
            SubmitResultState.None,
            DefaultLanguageFromDetection: admission.SetsDefaultLanguage);

    private async Task PromoteCreatedEpisodeIfEligible(
        Podcast podcast,
        Episode episode,
        EpisodeCreationSource creationSource)
    {
        var utcNow = DateTime.UtcNow;
        var skipReason = HeroAutoPromoteSelector.GetSkipReason(podcast, episode, utcNow);
        if (skipReason != HeroAutoPromoteSkipReason.None)
        {
            var cutoff = skipReason == HeroAutoPromoteSkipReason.OutsideWeekWindow
                ? HeroAutoPromoteSelector.GetCutoff(utcNow)
                : (DateTime?)null;
            HeroAutoPromoteLogger.LogSkipped(
                heroLogger,
                skipReason,
                creationSource,
                episode.Id,
                podcast.Id,
                podcast.AlwaysPromoteAsHero,
                release: episode.ReleaseUtc,
                cutoff: cutoff,
                episodeResult: SubmitResultState.Created.ToString());
            return;
        }

        HeroAutoPromoteLogger.LogAttempt(
            heroLogger,
            creationSource,
            podcast.Id,
            [episode.Id]);
        await heroEpisodePromoter.PromoteAsync([episode.Id]);
    }
}