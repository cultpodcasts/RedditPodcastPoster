using Azure.Storage.Queues;
using RedditPodcastPoster.PushSubscriptions.Extensions;
using Api.Configuration;
using Api.Services.YouTube;
using RedditPodcastPoster.Configuration.Extensions;
using Api.Services.Catalogue;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Api.Dtos.Mapping;
using Api.Models;
using Api.Handlers.Discovery;
using Api.Handlers.LateUploads;
using Api.Services.LateUploads;
using Api.Handlers.DiscoverySchedule;
using Api.Handlers.DiscoverySubmissions;
using Api.Handlers.Episodes;
using Api.Handlers.Catalogue;
using Api.Handlers.Films;
using Api.Handlers.Homepage;
using Api.Handlers.People;
using Api.Handlers.Podcasts;
using Api.Handlers.Public;
using Api.Handlers.PushSubscriptions;
using Api.Handlers.SearchIndex;
using Api.Handlers.Subjects;
using Api.Handlers.SubmitUrl;
using Api.Handlers.SupportedLanguages;
using Api.Handlers.EliminationTerms;
using Api.Services.EliminationTerms;
using Api.Handlers.TitleCasingRules;
using Api.Handlers.XPostOrder;
using Api.Handlers.News;
using Api.Handlers.TvShows;
using Api.Resolvers;
using Api.Services.Discovery;
using Api.Services.DiscoverySchedule;
using Api.Services.Episodes;
using Api.Services.Films;
using Api.Services.Homepage;
using Api.Services.People;
using Api.Handlers.Proposals;
using Api.Services.Proposals;
using Api.Services.Podcasts;
using Api.Services.Public;
using Api.Services.PushSubscriptions;
using Api.Services.SearchIndex;
using Api.Services.Subjects;
using Api.Services.SubmitUrl;
using Api.Services.SupportedLanguages;
using Api.Services.TitleCasingRules;
using Api.Services.XPostOrder;
using Api.Services.News;
using Api.Services.TvShows;

namespace Api.Extensions;

/// <summary>
/// Area-scoped DI registration for Cloud/Api handlers and services.
/// Called from <see cref="Ioc"/> after domain library Add* extensions.
/// </summary>
public static class ApiAreaServiceCollectionExtensions
{
    /// <summary>Applying approved edit proposals (cultpodcasts/Api#603).</summary>
    public static IServiceCollection AddApiProposals(this IServiceCollection services)
    {
        services.AddHttpClient<IProposalReader, ProposalReader>(client => client.Timeout = TimeSpan.FromSeconds(10));
        return services.AddScoped<IPostProposalApplyHandler, PostProposalApplyHandler>();
    }

    public static IServiceCollection AddApiEpisodes(this IServiceCollection services) =>
        services
            .AddCatalogueEditing()
            .AddScoped<EpisodeSearchIndexCleanup>()
            .AddScoped<EpisodeDtoMapper>()
            .AddScoped<EpisodeChangeApplier>()
            .AddScoped<IEpisodeDeleteService, EpisodeDeleteService>()
            .AddScoped<IEpisodeGetService, EpisodeGetService>()
            .AddScoped<IEpisodeOutgoingService, EpisodeOutgoingService>()
            .AddScoped<IEpisodeAwaitingApprovalService, EpisodeAwaitingApprovalService>()
            .AddScoped<EpisodeUpdateService>()
            .AddScoped<IEpisodeUpdateService>(sp =>
            {
                var inner = sp.GetRequiredService<EpisodeUpdateService>();
                return TimedEpisodeUpdateService.EnableDiagnosticTiming
                    ? new TimedEpisodeUpdateService(
                        inner,
                        sp.GetRequiredService<ILogger<TimedEpisodeUpdateService>>())
                    : inner;
            })
            .AddScoped<IEpisodePublishService, EpisodePublishService>()
            .AddScoped<IEpisodeFilmMoveService, EpisodeFilmMoveService>()
            .AddScoped<IPostEpisodeFilmMoveHandler, PostEpisodeFilmMoveHandler>()
            .AddScoped<IPostEpisodeFilmMovePreviewHandler, PostEpisodeFilmMovePreviewHandler>()
            .AddScoped<IEpisodePodcastMoveService, EpisodePodcastMoveService>()
            .AddScoped<IPostEpisodePodcastMoveHandler, PostEpisodePodcastMoveHandler>()
            .AddScoped<IEpisodeMergeService, EpisodeMergeService>()
            .AddScoped<IPostEpisodeMergeHandler, PostEpisodeMergeHandler>()
            .AddScoped<IEpisodeTrailerAttachService, EpisodeTrailerAttachService>()
            .AddScoped<IPostEpisodeTrailerAttachHandler, PostEpisodeTrailerAttachHandler>()
            .AddScoped<IEpisodeTvShowTrailerAttachService, EpisodeTvShowTrailerAttachService>()
            .AddScoped<IPostEpisodeTvShowTrailerAttachHandler, PostEpisodeTvShowTrailerAttachHandler>()
            .AddScoped<IYouTubeAlternateAttachService, YouTubeAlternateAttachService>()
            .AddScoped<IPostEpisodeYouTubeAlternateAttachHandler, PostEpisodeYouTubeAlternateAttachHandler>()
            .AddScoped<IPostEpisodeYouTubeAlternatePreviewHandler, PostEpisodeYouTubeAlternatePreviewHandler>()
            .AddScoped<IEpisodeAttachRestoreService, EpisodeAttachRestoreService>()
            .AddScoped<IPostEpisodeAttachRestoreHandler, PostEpisodeAttachRestoreHandler>()
            .AddScoped<IEpisodeTvShowMoveService, EpisodeTvShowMoveService>()
            .AddScoped<IPostEpisodeTvShowMoveHandler, PostEpisodeTvShowMoveHandler>()
            .AddScoped<IEpisodeNewsMoveService, EpisodeNewsMoveService>()
            .AddScoped<IPostEpisodeNewsMoveHandler, PostEpisodeNewsMoveHandler>()
            .AddScoped<IEpisodeNewsMovePreviewService, EpisodeNewsMovePreviewService>()
            .AddScoped<IPostEpisodeNewsMovePreviewHandler, PostEpisodeNewsMovePreviewHandler>()
            .AddScoped<IPostPodcastNewsMoveHandler, PostPodcastNewsMoveHandler>()
            .AddScoped<IDeleteEpisodeHandler, DeleteEpisodeHandler>()
            .AddScoped<IGetEpisodeHandler, GetEpisodeHandler>()
            .AddScoped<IGetOutgoingEpisodesHandler, GetOutgoingEpisodesHandler>()
            .AddScoped<IGetAwaitingApprovalEpisodesHandler, GetAwaitingApprovalEpisodesHandler>()
            .AddScoped<IPostEpisodeHandler, PostEpisodeHandler>()
            .AddScoped<IPublishEpisodeHandler, PublishEpisodeHandler>()
            .AddTimeProviderIfMissing();

    public static IServiceCollection AddApiPodcasts(this IServiceCollection services) =>
        services
            .AddScoped<PodcastEpisodeProjectionHelper>()
            .AddScoped<PodcastChangeApplier>()
            .AddScoped<IYouTubePlaylistGuard, YouTubePlaylistGuard>()
            .AddScoped<IChannelWideYouTubeClaimGuard, ChannelWideYouTubeClaimGuard>()
            .AddScoped<IPodcastGetService, PodcastGetService>()
            .AddScoped<IPodcastMergePreviewService, PodcastMergePreviewService>()
            .AddScoped<IEpisodeKeepAsPodcastService, EpisodeKeepAsPodcastService>()
            .AddScoped<IKeepAsPodcastHandler, KeepAsPodcastHandler>()
            .AddScoped<IGetPodcastMergePreviewHandler, GetPodcastMergePreviewHandler>()
            .AddScoped<IPodcastMergeEnqueueService, PodcastMergeEnqueueService>()
            .AddScoped<IPodcastMergeJobRunner, PodcastMergeJobRunner>()
            .AddScoped<IPodcastMergeStatusService, PodcastMergeStatusService>()
            .AddScoped<IPodcastMergeUndoService, PodcastMergeUndoService>()
            .AddScoped<IPostPodcastMergeUndoHandler, PostPodcastMergeUndoHandler>()
            .AddScoped<IPostPodcastMergeHandler, PostPodcastMergeHandler>()
            .AddScoped<IGetPodcastMergeStatusHandler, GetPodcastMergeStatusHandler>()
            .AddSingleton<IPodcastMergeQueue>(_ => new PodcastMergeQueue(
                new Lazy<QueueClient>(() =>
                    PodcastKindTransferQueueClientFactory.Create(PodcastMergeQueueMessage.QueueName))))
            .AddScoped<IPodcastUpdateService, PodcastUpdateService>()
            .AddScoped<IPodcastKindTransferService, PodcastKindTransferService>()
            .AddScoped<IPodcastKindTransferEnqueueService, PodcastKindTransferEnqueueService>()
            .AddScoped<IPodcastKindTransferStatusService, PodcastKindTransferStatusService>()
            .AddScoped<IPodcastKindTransferJobUpdater, PodcastKindTransferJobUpdater>()
            .AddScoped<IPodcastKindTransferQueueProcessor, PodcastKindTransferQueueProcessor>()
            .AddSingleton(_ => PodcastKindTransferQueueClientFactory.Create())
            .AddSingleton<IPodcastKindTransferQueue, PodcastKindTransferQueue>()
            .AddScoped<IPodcastIndexService, PodcastIndexService>()
            .AddScoped<IPodcastBacklogConfirmEnqueueService, PodcastBacklogConfirmEnqueueService>()
            .AddScoped<IPodcastBacklogConfirmStatusService, PodcastBacklogConfirmStatusService>()
            .AddScoped<IPodcastBacklogConfirmProcessor, PodcastBacklogConfirmProcessor>()
            .AddSingleton<IPodcastBacklogConfirmQueue>(sp => new PodcastBacklogConfirmQueue(
                new Lazy<QueueClient>(() =>
                    PodcastKindTransferQueueClientFactory.Create(PodcastBacklogConfirmQueueMessage.QueueName)),
                sp.GetRequiredService<ILogger<PodcastBacklogConfirmQueue>>()))
            .AddScoped<IPodcastRenameService, PodcastRenameService>()
            .AddScoped<IGetPodcastHandler, GetPodcastHandler>()
            .AddScoped<IPostPodcastHandler, PostPodcastHandler>()
            .AddScoped<IPostPodcastKindTransferHandler, PostPodcastKindTransferHandler>()
            .AddScoped<IPostPodcastKindTransferPreviewHandler, PostPodcastKindTransferPreviewHandler>()
            .AddScoped<IGetPodcastKindTransferStatusHandler, GetPodcastKindTransferStatusHandler>()
            .AddScoped<IIndexPodcastHandler, IndexPodcastHandler>()
            .AddScoped<IRenamePodcastHandler, RenamePodcastHandler>()
            .AddScoped<IPodcastEpisodeResolver, PodcastEpisodeResolver>()
            .AddScoped<ICataloguePlayableResolver, CataloguePlayableResolver>()
            .AddTimeProviderIfMissing();

    public static IServiceCollection AddApiTvShows(this IServiceCollection services) =>
        services
            .AddCatalogueEditing()
            .AddScoped<ITvShowService, TvShowService>()
            .AddScoped<IGetTvShowHandler, GetTvShowHandler>()
            .AddScoped<IPostTvShowHandler, PostTvShowHandler>()
            .AddScoped<ITvShowEpisodeService, TvShowEpisodeService>()
            .AddScoped<IGetTvShowEpisodeHandler, GetTvShowEpisodeHandler>()
            .AddScoped<IPostTvShowEpisodeHandler, PostTvShowEpisodeHandler>()
            .AddScoped<IDeleteTvShowEpisodeHandler, DeleteTvShowEpisodeHandler>();

    /// <summary>Shared by the news, TV and film editors (post-status retraction, rename). Safe to call more than once.</summary>
    private static IServiceCollection AddCatalogueEditing(this IServiceCollection services)
    {
        services.TryAddScoped<IPlayableGuestDtoEnricher, PlayableGuestDtoEnricher>();
        services.TryAddScoped<IPlayableSocialRetraction, PlayableSocialRetraction>();
        services.TryAddScoped<IServiceIdsUniqueness, ServiceIdsUniqueness>();
        services.TryAddScoped<IYouTubePlaylistGuard, YouTubePlaylistGuard>();
        services.TryAddScoped<IChannelWideYouTubeClaimGuard, ChannelWideYouTubeClaimGuard>();
        services.TryAddScoped<PlayableSearchRename>();
        services.TryAddScoped<CataloguePlayableSearchSync>();
        services.TryAddScoped<ICatalogueSubmitD1Push, CatalogueSubmitD1Push>();
        services.TryAddScoped<ICatalogueRenameService, CatalogueRenameService>();
        services.TryAddScoped<ICatalogueRenameHandler, CatalogueRenameHandler>();
        services.TryAddScoped<ICatalogueParentIndexService, CatalogueParentIndexService>();
        services.TryAddScoped<ICatalogueIndexHandler, CatalogueIndexHandler>();
        services.TryAddScoped<ICatalogueIdentityLookupService, CatalogueIdentityLookupService>();
        services.TryAddScoped<ICatalogueIdentityLookupHandler, CatalogueIdentityLookupHandler>();
        return services;
    }

    public static IServiceCollection AddApiNews(this IServiceCollection services) =>
        services
            .AddCatalogueEditing()
            .AddScoped<INewsOrganisationService, NewsOrganisationService>()
            .AddScoped<IGetNewsOrganisationHandler, GetNewsOrganisationHandler>()
            .AddScoped<IGetNewsOrganisationShowsHandler, GetNewsOrganisationShowsHandler>()
            .AddScoped<IPostNewsOrganisationHandler, PostNewsOrganisationHandler>()
            .AddScoped<INewsShowService, NewsShowService>()
            .AddScoped<IPostNewsShowCreateHandler, PostNewsShowCreateHandler>()
            .AddScoped<IGetNewsShowHandler, GetNewsShowHandler>()
            .AddScoped<IPostNewsShowHandler, PostNewsShowHandler>()
            .AddScoped<IPostNewsShowChangePreviewHandler, PostNewsShowChangePreviewHandler>()
            .AddScoped<INewsReportService, NewsReportService>()
            .AddScoped<IGetNewsReportHandler, GetNewsReportHandler>()
            .AddScoped<IPostNewsReportHandler, PostNewsReportHandler>()
            .AddScoped<IDeleteNewsReportHandler, DeleteNewsReportHandler>()
            .AddScoped<INewsReportTvShowMoveService, NewsReportTvShowMoveService>()
            .AddScoped<IPostNewsReportTvShowMoveHandler, PostNewsReportTvShowMoveHandler>()
            .AddScoped<INewsReportFilmMoveService, NewsReportFilmMoveService>()
            .AddScoped<IPostNewsReportFilmMoveHandler, PostNewsReportFilmMoveHandler>()
            .AddScoped<IPostNewsReportFilmMovePreviewHandler, PostNewsReportFilmMovePreviewHandler>()
            .AddScoped<INewsReportOrganisationMoveService, NewsReportOrganisationMoveService>()
            .AddScoped<IPostNewsReportOrganisationMoveHandler, PostNewsReportOrganisationMoveHandler>()
            .AddScoped<INewsReportNewsShowMoveService, NewsReportNewsShowMoveService>()
            .AddScoped<IPostNewsReportNewsShowMoveHandler, PostNewsReportNewsShowMoveHandler>()
            .AddScoped<IPostNewsReportNewsShowMovePreviewHandler, PostNewsReportNewsShowMovePreviewHandler>()
            .AddScoped<INewsReportShowClearPreviewService, NewsReportShowClearPreviewService>()
            .AddScoped<IPostNewsReportShowClearPreviewHandler, PostNewsReportShowClearPreviewHandler>()
            .AddScoped<INewsShowCreatePreviewService, NewsShowCreatePreviewService>()
            .AddScoped<IPostNewsShowCreatePreviewHandler, PostNewsShowCreatePreviewHandler>()
            .AddScoped<ITvShowNewsShowMoveService, TvShowNewsShowMoveService>()
            .AddScoped<IPostTvShowNewsShowMoveHandler, PostTvShowNewsShowMoveHandler>()
            .AddScoped<INewsOrganisationDeleteService, NewsOrganisationDeleteService>()
            .AddScoped<IDeleteNewsOrganisationHandler, DeleteNewsOrganisationHandler>()
            .AddTimeProviderIfMissing();

    public static IServiceCollection AddApiFilms(this IServiceCollection services) =>
        services
            .AddCatalogueEditing()
            .AddScoped<IFilmService, FilmService>()
            .AddScoped<IGetFilmHandler, GetFilmHandler>()
            .AddScoped<IGetFilmCandidatesHandler, GetFilmCandidatesHandler>()
            .AddScoped<IGetDiscoveryFilmCandidatesHandler, GetDiscoveryFilmCandidatesHandler>()
            .AddScoped<IPostFilmHandler, PostFilmHandler>()
            .AddScoped<IFilmCreateService, FilmCreateService>()
            .AddScoped<IPostFilmCreateHandler, PostFilmCreateHandler>()
            .AddScoped<IDeleteFilmHandler, DeleteFilmHandler>();

    public static IServiceCollection AddApiPeople(this IServiceCollection services) =>
        services
            .AddScoped<IPersonGetAllService, PersonGetAllService>()
            .AddScoped<IPersonGetService, PersonGetService>()
            .AddScoped<IPersonUpdateService, PersonUpdateService>()
            .AddScoped<IPersonCreateService, PersonCreateService>()
            .AddScoped<IGetAllPeopleHandler, GetAllPeopleHandler>()
            .AddScoped<IGetPersonHandler, GetPersonHandler>()
            .AddScoped<IPostPersonHandler, PostPersonHandler>()
            .AddScoped<IPutPersonHandler, PutPersonHandler>();

    public static IServiceCollection AddApiSubjects(this IServiceCollection services) =>
        services
            .AddScoped<SubjectChangeApplier>()
            .AddScoped<ISubjectGetService, SubjectGetService>()
            .AddScoped<ISubjectUpdateService, SubjectUpdateService>()
            .AddScoped<ISubjectCreateService, SubjectCreateService>()
            .AddScoped<IGetSubjectHandler, GetSubjectHandler>()
            .AddScoped<IPostSubjectHandler, PostSubjectHandler>()
            .AddScoped<IPutSubjectHandler, PutSubjectHandler>();

    public static IServiceCollection AddApiPublic(this IServiceCollection services) =>
        services
            .AddScoped<IGetPublicEpisodeHandler, GetPublicEpisodeHandler>()
            .AddScoped<IPublicEpisodeGetService, PublicEpisodeGetService>();

    public static IServiceCollection AddApiHomepage(this IServiceCollection services) =>
        services
            .AddScoped<IPublishHomepageHandler, PublishHomepageHandler>()
            .AddScoped<IHomepagePublishService, HomepagePublishService>();

    public static IServiceCollection AddApiDiscoveryReviewNotifications(this IServiceCollection services) =>
        services.AddDiscoveryReviewNotifications();

    public static IServiceCollection AddApiPushSubscriptions(this IServiceCollection services) =>
        services
            .AddScoped<ICreatePushSubscriptionHandler, CreatePushSubscriptionHandler>()
            .AddScoped<IPushSubscriptionCreateService, PushSubscriptionCreateService>();

    public static IServiceCollection AddApiSearchIndex(this IServiceCollection services) =>
        services
            .AddScoped<IRunSearchIndexHandler, RunSearchIndexHandler>()
            .AddScoped<ISearchIndexRunService, SearchIndexRunService>();

    public static IServiceCollection AddApiSubmitUrl(this IServiceCollection services) =>
        services
            .AddScoped<IPostSubmitUrlHandler, PostSubmitUrlHandler>()
            .AddScoped<IGetSubmitUrlLookupHandler, GetSubmitUrlLookupHandler>()
            .AddScoped<IPostSubmitUrlPrepareHandler, PostSubmitUrlPrepareHandler>()
            .AddScoped<IPostSubmitUrlExtractHandler, PostSubmitUrlExtractHandler>()
            .AddScoped<ISubmitUrlService, SubmitUrlService>()
            .AddScoped<ISubmitUrlLookupService, SubmitUrlLookupService>()
            .AddScoped<ISubmitUrlLookupAnnotator, SubmitUrlLookupAnnotator>()
            .AddScoped<ISubmitUrlPrepareService, SubmitUrlPrepareService>();

    public static IServiceCollection AddApiDiscovery(this IServiceCollection services) =>
        services
            .AddScoped<IDiscoveryCurationGetService, DiscoveryCurationGetService>()
            .AddScoped<IDiscoveryCurationSubmitService, DiscoveryCurationSubmitService>()
            .AddScoped<IDiscoverySubmissionHoldService, DiscoverySubmissionHoldService>()
            .AddTimeProviderIfMissing()
            .AddScoped<IGetDiscoveryCurationHandler, GetDiscoveryCurationHandler>()
            .AddScoped<IPostDiscoveryCurationHandler, PostDiscoveryCurationHandler>()
            .AddScoped<IPostDiscoverySubmitOutcomeHandler, PostDiscoverySubmitOutcomeHandler>()
            .AddScoped<IDiscoveryChannelBanService, DiscoveryChannelBanService>()
            .AddScoped<IPostDiscoveryChannelBanHandler, PostDiscoveryChannelBanHandler>()
            .AddScoped<IDiscoveryIdentityHoldRecorder, DiscoveryIdentityHoldRecorder>()
            .AddScoped<IDiscoveryIdentityHoldService, DiscoveryIdentityHoldService>()
            .AddScoped<IGetDiscoveryIdentityHoldsHandler, GetDiscoveryIdentityHoldsHandler>()
            .AddScoped<IPostDiscoveryIdentityHoldResolveHandler, PostDiscoveryIdentityHoldResolveHandler>()
            .AddScoped<IPostDiscoveryIdentityHoldDismissHandler, PostDiscoveryIdentityHoldDismissHandler>()
            .AddScoped<ILateUploadApplier, LateUploadApplier>()
            .AddScoped<ILateUploadService, LateUploadService>()
            .AddScoped<IGetLateUploadsHandler, GetLateUploadsHandler>()
            .AddScoped<IPostLateUploadDecideHandler, PostLateUploadDecideHandler>()
            .AddScoped<IDiscoverySubmissionReviewService, DiscoverySubmissionReviewService>()
            // Own QueueClients: the container's QueueClient singleton is the kind-transfer queue (#1415).
            // The poison client is this singleton, not a new credential on every enqueue.
            .AddSingleton<IDiscoverySubmissionApplyQueue>(sp => new DiscoverySubmissionApplyQueue(
                PodcastKindTransferQueueClientFactory.Create(DiscoverySubmissionApplyQueueMessage.QueueName),
                PodcastKindTransferQueueClientFactory.Create(DiscoverySubmissionApplyQueueMessage.PoisonQueueName),
                sp.GetRequiredService<ILogger<DiscoverySubmissionApplyQueue>>()))
            .AddScoped<IDiscoverySubmissionIngestedEpisodes, DiscoverySubmissionIngestedEpisodes>()
            .AddScoped<IGetDiscoverySubmissionsHandler, GetDiscoverySubmissionsHandler>()
            .AddScoped<IGetDiscoverySubmissionHandler, GetDiscoverySubmissionHandler>()
            .AddScoped<IPutDiscoverySubmissionReviewHandler, PutDiscoverySubmissionReviewHandler>()
            .AddScoped<IDeleteDiscoverySubjectSuggestionHandler, DeleteDiscoverySubjectSuggestionHandler>()
            .AddScoped<IPostDiscoverySubmissionApplyHandler, PostDiscoverySubmissionApplyHandler>()
            .AddScoped<IPostDiscoverySubmissionRetryHandler, PostDiscoverySubmissionRetryHandler>()
            .AddScoped<IPostDiscoverySubmissionReleaseHandler, PostDiscoverySubmissionReleaseHandler>()
            .AddScoped<IPostDiscoveryReportReleaseHandler, PostDiscoveryReportReleaseHandler>()
            .AddScoped<IPostDiscoverySubmissionStateHandler, PostDiscoverySubmissionStateHandler>()
            .AddScoped<IPostDiscoverySubmissionConvertHandler, PostDiscoverySubmissionConvertHandler>()
            .AddTimeProviderIfMissing();

    public static IServiceCollection AddApiXPostOrder(this IServiceCollection services) =>
        services
            .AddScoped<IXPostOrderGetService, XPostOrderGetService>()
            .AddScoped<IXPostOrderUpdateService, XPostOrderUpdateService>()
            .AddScoped<IGetXPostOrderHandler, GetXPostOrderHandler>()
            .AddScoped<IXPostQueueGetService, XPostQueueGetService>()
            .AddScoped<IGetXPostQueueHandler, GetXPostQueueHandler>()
            .AddScoped<IPutXPostOrderHandler, PutXPostOrderHandler>()
            .AddTimeProviderIfMissing();

    public static IServiceCollection AddApiDiscoverySchedule(this IServiceCollection services) =>
        services
            .AddScoped<IDiscoveryScheduleGetService, DiscoveryScheduleGetService>()
            .AddScoped<IDiscoveryScheduleUpdateService, DiscoveryScheduleUpdateService>()
            .AddScoped<IGetDiscoveryScheduleHandler, GetDiscoveryScheduleHandler>()
            .AddScoped<IPutDiscoveryScheduleHandler, PutDiscoveryScheduleHandler>()
            .AddTimeProviderIfMissing();

    public static IServiceCollection AddApiSupportedLanguages(this IServiceCollection services) =>
        services
            .AddScoped<ISupportedLanguagesGetService, SupportedLanguagesGetService>()
            .AddScoped<ISupportedLanguagesUpdateService, SupportedLanguagesUpdateService>()
            .AddScoped<IGetSupportedLanguagesHandler, GetSupportedLanguagesHandler>()
            .AddScoped<IPostSupportedLanguagesHandler, PostSupportedLanguagesHandler>()
            .AddScoped<IDeleteSupportedLanguagesHandler, DeleteSupportedLanguagesHandler>()
            .AddScoped<IGetNeutralCulturesHandler, GetNeutralCulturesHandler>()
            .AddScoped<RedditPodcastPoster.UrlSubmission.Languages.ISupportedLanguageRegistrar, SupportedLanguageRegistrar>();

    public static IServiceCollection AddApiEliminationTerms(this IServiceCollection services) =>
        services
            .AddScoped<IGetEliminationTermsHandler, GetEliminationTermsHandler>()
            .AddScoped<IPostEliminationTermHandler, PostEliminationTermHandler>()
            .AddScoped<IDeleteEliminationTermHandler, DeleteEliminationTermHandler>()
            .AddScoped<IGetEliminationTermMatchesHandler, GetEliminationTermMatchesHandler>()
            .AddScoped<IPostEliminationTermPreviewHandler, PostEliminationTermPreviewHandler>()
            .AddScoped<IPostEliminationTermDeletePreviewHandler, PostEliminationTermDeletePreviewHandler>()
            .AddScoped<IEliminationTermSweep, EliminationTermSweep>()
            .AddSingleton<IEliminationTermSweepQueue>(_ => new EliminationTermSweepQueue(
                new Lazy<QueueClient>(() =>
                    PodcastKindTransferQueueClientFactory.Create(EliminationTermSweepQueueMessage.QueueName))));

    public static IServiceCollection AddApiTitleCasingRules(this IServiceCollection services) =>
        services
            .AddScoped<ITitleCasingRulesGetService, TitleCasingRulesGetService>()
            .AddScoped<ITitleCasingRulesUpdateService, TitleCasingRulesUpdateService>()
            .AddScoped<IGetTitleCasingRulesByLanguageHandler, GetTitleCasingRulesByLanguageHandler>()
            .AddScoped<IPostTitleCasingRulesLowerCaseTermHandler, PostTitleCasingRulesLowerCaseTermHandler>()
            .AddScoped<IDeleteTitleCasingRulesLowerCaseTermHandler, DeleteTitleCasingRulesLowerCaseTermHandler>()
            .AddScoped<IPostTitleCasingRulesKnownTermHandler, PostTitleCasingRulesKnownTermHandler>()
            .AddScoped<IDeleteTitleCasingRulesKnownTermHandler, DeleteTitleCasingRulesKnownTermHandler>()
            .AddScoped<IPostKnownTermPreviewHandler, PostKnownTermPreviewHandler>()
            .AddScoped<IPostKnownTermDeletePreviewHandler, PostKnownTermDeletePreviewHandler>()
            .AddScoped<IPostTitleCasingRulesIgnoredSubjectHandler, PostTitleCasingRulesIgnoredSubjectHandler>()
            .AddScoped<IDeleteTitleCasingRulesIgnoredSubjectHandler, DeleteTitleCasingRulesIgnoredSubjectHandler>();

    private static IServiceCollection AddTimeProviderIfMissing(this IServiceCollection services)
    {
        services.TryAddSingleton(TimeProvider.System);
        return services;
    }
}
