using Microsoft.Azure.Cosmos;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using RedditPodcastPoster.Configuration.Extensions;
using RedditPodcastPoster.DependencyInjection;
using RedditPodcastPoster.Models.News;
using RedditPodcastPoster.Models.Podcasts;
using RedditPodcastPoster.Models.Subjects;
using RedditPodcastPoster.Persistence.Abstractions.Factories;
using RedditPodcastPoster.Persistence.Abstractions.FileKeys;
using RedditPodcastPoster.Persistence.FileKeys;
using RedditPodcastPoster.Persistence.Abstractions.Providers;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using RedditPodcastPoster.Persistence.Configuration;
using RedditPodcastPoster.Persistence.Factories;
using RedditPodcastPoster.Persistence.Lookups;
using RedditPodcastPoster.Persistence.Providers;
using RedditPodcastPoster.Persistence.Repositories;
using RedditPodcastPoster.Persistence.Validators;
using RedditPodcastPoster.Persistence.Writes;
using RedditPodcastPoster.Persistence.Writers;
using RedditPodcastPoster.PodcastServices.Abstractions;
using RedditPodcastPoster.PodcastServices.Abstractions.Stores;
using RedditPodcastPoster.Text.EliminationTerms;
using RedditPodcastPoster.Text.TitleCasing;
using RedditPodcastPoster.Persistence.Abstractions.Auditing;
using System.Reflection;

namespace RedditPodcastPoster.Persistence.Extensions;

public static class ServiceCollectionExtensions
{
    extension(IServiceCollection services)
    {
        /// <summary>
        /// Cosmos repositories. Does not register episodes domain or merge orchestration â€” callers that
        /// resolve matcher, merger, or UrlSubmission enrichers must call <c>AddEpisodesDomain()</c>, <c>AddEpisodeLookup()</c> and
        /// <c>AddPodcastServices()</c> explicitly at the composition root.
        /// </summary>
        public IServiceCollection AddRepositories()
        {
            services
                .AddSingleton<IAuditActorAccessor>(_ =>
                    new AuditActorAccessor(Assembly.GetEntryAssembly()?.GetName().Name))
                .AddSingleton<IPlayableWritePolicy>(s => new PlayableWritePolicy(
                    s.GetRequiredService<IAuditActorAccessor>(),
                    s.GetRequiredService<IOptions<PlayableAuditOptions>>(),
                    s.GetService<TimeProvider>() ?? TimeProvider.System,
                    s.GetRequiredService<Microsoft.Extensions.Logging.ILogger<PlayableWritePolicy>>()))
                .AddSingleton<ICosmosDbClientFactory, CosmosDbClientFactory>()
                .AddSingleton(sp => sp.GetRequiredService<ICosmosDbClientFactory>().Create())
                .AddSingleton<ICosmosDbContainerFactory, CosmosDbContainerFactory>()
                .AddSingleton<IPodcastRepository>(s =>
                {
                    var containerFactory = s.GetRequiredService<ICosmosDbContainerFactory>();
                    var logger = s.GetRequiredService<Microsoft.Extensions.Logging.ILogger<PodcastRepository>>();
                    return new PodcastRepository(
                        containerFactory.CreatePodcastsContainer(),
                        logger,
                        s.GetRequiredService<IFileKeyClaimStore>(),
                        containerFactory.CreateNewsPodcastsContainer(),
                        s.GetRequiredService<IParentKindTransferLockStore>(),
                        s.GetRequiredService<IParentKindTransferJobStore>());
                })
                .AddSingleton<IParentKindTransferWriter<Podcast>>(s =>
                    s.GetRequiredService<IPodcastRepository>() as IParentKindTransferWriter<Podcast>
                    ?? throw new InvalidOperationException(
                        $"{nameof(IPodcastRepository)} is not a transfer writer."))
                .AddSingleton<INewsPodcastRepository>(s =>
                {
                    var containerFactory = s.GetRequiredService<ICosmosDbContainerFactory>();
                    var logger = s.GetRequiredService<Microsoft.Extensions.Logging.ILogger<NewsPodcastRepository>>();
                    return new NewsPodcastRepository(
                        containerFactory.CreateNewsPodcastsContainer(),
                        logger,
                        s.GetRequiredService<IFileKeyClaimStore>(),
                        containerFactory.CreatePodcastsContainer(),
                        s.GetRequiredService<IParentKindTransferLockStore>(),
                        s.GetRequiredService<IParentKindTransferJobStore>());
                })
                .AddSingleton<IAllPodcastRepository, AllPodcastRepository>()
                .AddSingleton<IParentKindTransferWriter<NewsPodcast>>(s =>
                    s.GetRequiredService<INewsPodcastRepository>() as IParentKindTransferWriter<NewsPodcast>
                    ?? throw new InvalidOperationException(
                        $"{nameof(INewsPodcastRepository)} is not a transfer writer."))
                .AddSingleton<ILookupRepository>(s =>
                {
                    var containerFactory = s.GetRequiredService<ICosmosDbContainerFactory>();
                    var logger = s.GetRequiredService<Microsoft.Extensions.Logging.ILogger<LookupRepository>>();
                    return new LookupRepository(containerFactory.CreateLookUpsContainer(), logger);
                })
                .AddSingleton<ILanguageTitleCasingRulesRepository>(s =>
                {
                    var containerFactory = s.GetRequiredService<ICosmosDbContainerFactory>();
                    var logger = s.GetRequiredService<Microsoft.Extensions.Logging.ILogger<LanguageTitleCasingRulesRepository>>();
                    return new LanguageTitleCasingRulesRepository(
                        containerFactory.CreateTitleCasingRulesContainer(),
                        logger);
                })
                .AddSingleton<IEpisodeRepository>(s =>
                {
                    var containerFactory = s.GetRequiredService<ICosmosDbContainerFactory>();
                    var lookupRepository = s.GetRequiredService<ILookupRepository>();
                    var podcastRepository = s.GetRequiredService<IAllPodcastRepository>();
                    var logger = s.GetRequiredService<Microsoft.Extensions.Logging.ILogger<EpisodeRepository>>();
                    return new EpisodeRepository(
                        containerFactory.CreateEpisodesContainer(),
                        lookupRepository,
                        podcastRepository,
                        logger,
                        s.GetRequiredService<IPlayableWritePolicy>());
                })
                .AddSingleton<ITvShowRepository>(s =>
                {
                    var containerFactory = s.GetRequiredService<ICosmosDbContainerFactory>();
                    var logger = s.GetRequiredService<Microsoft.Extensions.Logging.ILogger<TvShowRepository>>();
                    return new TvShowRepository(
                        containerFactory.CreateTvShowsContainer(),
                        logger,
                        s.GetRequiredService<IFileKeyClaimStore>());
                })
                .AddSingleton<ITvShowEpisodeRepository>(s =>
                {
                    var containerFactory = s.GetRequiredService<ICosmosDbContainerFactory>();
                    var logger = s.GetRequiredService<Microsoft.Extensions.Logging.ILogger<TvShowEpisodeRepository>>();
                    return new TvShowEpisodeRepository(
                        containerFactory.CreateTvShowEpisodesContainer(),
                        logger,
                        s.GetRequiredService<IPlayableWritePolicy>());
                })
                .AddSingleton<IFilmRepository>(s =>
                {
                    var containerFactory = s.GetRequiredService<ICosmosDbContainerFactory>();
                    var logger = s.GetRequiredService<Microsoft.Extensions.Logging.ILogger<FilmRepository>>();
                    return new FilmRepository(
                        containerFactory.CreateFilmsContainer(),
                        logger,
                        s.GetRequiredService<IFileKeyClaimStore>(),
                        s.GetRequiredService<IPlayableWritePolicy>());
                })
                .AddSingleton<INewsOrganisationRepository>(s =>
                {
                    var containerFactory = s.GetRequiredService<ICosmosDbContainerFactory>();
                    var logger = s.GetRequiredService<Microsoft.Extensions.Logging.ILogger<NewsOrganisationRepository>>();
                    return new NewsOrganisationRepository(
                        containerFactory.CreateNewsOrganisationsContainer(),
                        logger,
                        s.GetRequiredService<IFileKeyClaimStore>());
                })
                .AddSingleton<INewsShowRepository>(s =>
                {
                    var containerFactory = s.GetRequiredService<ICosmosDbContainerFactory>();
                    var logger = s.GetRequiredService<Microsoft.Extensions.Logging.ILogger<NewsShowRepository>>();
                    return new NewsShowRepository(
                        containerFactory.CreateNewsShowsContainer(),
                        logger,
                        s.GetRequiredService<IFileKeyClaimStore>());
                })
                .AddSingleton<INewsReportRepository>(s =>
                {
                    var containerFactory = s.GetRequiredService<ICosmosDbContainerFactory>();
                    var logger = s.GetRequiredService<Microsoft.Extensions.Logging.ILogger<NewsReportRepository>>();
                    return new NewsReportRepository(
                        containerFactory.CreateNewsReportsContainer(),
                        logger,
                        s.GetRequiredService<IPlayableWritePolicy>());
                })
                .AddSingleton<IFileKeyClaimStore>(s =>
                    new FileKeyClaimStore(
                        s.GetRequiredService<ICosmosDbContainerFactory>().CreateFileKeyClaimsContainer(),
                        s.GetRequiredService<Microsoft.Extensions.Logging.ILogger<FileKeyClaimStore>>()))
                // CosmosDbDownloader backup reader (#1765): the same FileKeyClaimStore instance, no second singleton.
                .AddSingleton<IFileKeyClaimBackupReader>(s =>
                    s.GetRequiredService<IFileKeyClaimStore>() as IFileKeyClaimBackupReader
                    ?? throw new InvalidOperationException(
                        $"{nameof(IFileKeyClaimStore)} is not a {nameof(IFileKeyClaimBackupReader)}."))
                .AddScoped<IFileKeyAllocator, FileKeyAllocator>()
                .AddSingleton<IActivityRepository>(s =>
                {
                    var containerFactory = s.GetRequiredService<ICosmosDbContainerFactory>();
                    var logger = s.GetRequiredService<Microsoft.Extensions.Logging.ILogger<ActivityRepository>>();
                    return new ActivityRepository(containerFactory.CreateActivitiesContainer(), logger);
                })
                .AddSingleton<IJsonSerializerOptionsProvider, JsonSerializerOptionsProvider>()
                .AddSingleton<IEliminationTermsRepository, EliminationTermsRepository>()
                .AddSingleton<IYouTubeQuotaUsageStateStore, YouTubeQuotaUsageStateStore>()
                .AddSingleton<IYouTubeIndexerKeyStateStore, YouTubeIndexerKeyStateStore>()
                .AddSingleton<IYouTubeThumbnailRecheckCursorStore, YouTubeThumbnailRecheckCursorStore>()
                .AddSingleton<IParentKindTransferLockStore>(s =>
                    new ParentKindTransferLockStore(
                        s.GetRequiredService<ICosmosDbContainerFactory>().CreateLookUpsContainer(),
                        s.GetRequiredService<Microsoft.Extensions.Logging.ILogger<ParentKindTransferLockStore>>()))
                .AddSingleton<IParentMergeLockStore>(s =>
                    new ParentMergeLockStore(
                        s.GetRequiredService<ICosmosDbContainerFactory>().CreateLookUpsContainer(),
                        s.GetRequiredService<Microsoft.Extensions.Logging.ILogger<ParentMergeLockStore>>()))
                .AddSingleton<IFilmTrailerClaimStore>(s =>
                    new FilmTrailerClaimStore(
                        s.GetRequiredService<ICosmosDbContainerFactory>().CreateLookUpsContainer(),
                        s.GetRequiredService<Microsoft.Extensions.Logging.ILogger<FilmTrailerClaimStore>>()))
                .AddSingleton<ITvShowTrailerClaimStore>(s =>
                    new TvShowTrailerClaimStore(
                        s.GetRequiredService<ICosmosDbContainerFactory>().CreateLookUpsContainer(),
                        s.GetRequiredService<Microsoft.Extensions.Logging.ILogger<TvShowTrailerClaimStore>>()))
                .AddSingleton<IParentIndexingLockStore>(s =>
                    new ParentIndexingLockStore(
                        s.GetRequiredService<ICosmosDbContainerFactory>().CreateLookUpsContainer(),
                        s.GetRequiredService<Microsoft.Extensions.Logging.ILogger<ParentIndexingLockStore>>()))
                .AddSingleton<IIndexPreviewHandoffStore>(s =>
                    new IndexPreviewHandoffStore(
                        s.GetRequiredService<ICosmosDbContainerFactory>().CreateIndexPreviewHandoffsContainer(),
                        s.GetRequiredService<IJsonSerializerOptionsProvider>(),
                        s.GetRequiredService<Microsoft.Extensions.Logging.ILogger<IndexPreviewHandoffStore>>()))
                .AddSingleton<IStagedSubmissionRepository>(s =>
                    new StagedSubmissionRepository(
                        s.GetRequiredService<ICosmosDbContainerFactory>().CreateStagedSubmissionsContainer(),
                        s.GetService<TimeProvider>() ?? TimeProvider.System,
                        s.GetRequiredService<Microsoft.Extensions.Logging.ILogger<StagedSubmissionRepository>>()))
                .AddSingleton<IStagedSubmissionClaimStore>(s =>
                    new StagedSubmissionClaimStore(
                        s.GetRequiredService<ICosmosDbContainerFactory>().CreateStagedSubmissionClaimsContainer(),
                        s.GetRequiredService<Microsoft.Extensions.Logging.ILogger<StagedSubmissionClaimStore>>()))
                .AddSingleton<IParentKindTransferJobStore>(s =>
                    new ParentKindTransferJobStore(
                        s.GetRequiredService<ICosmosDbContainerFactory>().CreateParentKindTransferJobsContainer(),
                        s.GetRequiredService<Microsoft.Extensions.Logging.ILogger<ParentKindTransferJobStore>>()))
                .AddSingleton<IParentMergeJobStore>(s =>
                    new ParentMergeJobStore(
                        s.GetRequiredService<ICosmosDbContainerFactory>().CreateParentMergeJobsContainer()))
                .AddSingleton<IParentMergeBackupStore>(s =>
                    new ParentMergeBackupStore(
                        s.GetRequiredService<ICosmosDbContainerFactory>().CreateParentMergeBackupsContainer()))
                .AddSingleton<IBacklogConfirmJobStore>(s =>
                    new BacklogConfirmJobStore(
                        s.GetRequiredService<ICosmosDbContainerFactory>().CreateBacklogConfirmJobsContainer(),
                        s.GetRequiredService<Microsoft.Extensions.Logging.ILogger<BacklogConfirmJobStore>>()))
                .AddSingleton<IDiscoveryIdentityHoldStore>(s =>
                    new DiscoveryIdentityHoldStore(
                        s.GetRequiredService<ICosmosDbContainerFactory>().CreateDiscoveryIdentityHoldsContainer(),
                        s.GetRequiredService<Microsoft.Extensions.Logging.ILogger<DiscoveryIdentityHoldStore>>()))
                .AddSingleton<ILateUploadHoldStore>(s =>
                    new LateUploadHoldStore(
                        s.GetRequiredService<ICosmosDbContainerFactory>().CreateLateUploadHoldsContainer()))
                .AddSingleton<IFilmSearchPushWatermarkStore>(s =>
                    new FilmSearchPushWatermarkStore(
                        s.GetRequiredService<ICosmosDbContainerFactory>().CreateLookUpsContainer()))
                .AddSingleton<IEpisodeLookupMissesStore>(s =>
                    new EpisodeLookupMissesStore(
                        s.GetRequiredService<ICosmosDbContainerFactory>().CreateEpisodeLookupMissesContainer()))
                .AddSingleton<ID1SearchPushRetryStore>(s =>
                    new D1SearchPushRetryStore(
                        s.GetRequiredService<ICosmosDbContainerFactory>().CreateLookUpsContainer()))
                .AddSingleton<ID1SearchReconcileWatermarkStore>(s =>
                    new D1SearchReconcileWatermarkStore(
                        s.GetRequiredService<ICosmosDbContainerFactory>().CreateLookUpsContainer()))
                .AddSingleton<IXOAuth2TokenStore>(s =>
                    new XOAuth2TokenStore(
                        s.GetRequiredService<ICosmosDbContainerFactory>().CreateLookUpsContainer(),
                        s.GetRequiredService<Microsoft.Extensions.Logging.ILogger<XOAuth2TokenStore>>()))
                .AddSingleton<IXPostCuratorOrderStore>(s =>
                    new XPostCuratorOrderStore(
                        s.GetRequiredService<ICosmosDbContainerFactory>().CreateLookUpsContainer()))
                .AddSingleton<IXDailyPostSpendStore>(s =>
                    new XDailyPostSpendStore(
                        s.GetRequiredService<ICosmosDbContainerFactory>().CreateLookUpsContainer()))
                .AddSingleton<IXApiRateLimitStore>(s =>
                    new XApiRateLimitStore(
                        s.GetRequiredService<ICosmosDbContainerFactory>().CreateLookUpsContainer()))
                .BindConfiguration<CosmosDbSettings>("cosmosdb")
                .BindConfiguration<PlayableAuditOptions>("playableAudit")
                .AddSingleton<IValidateOptions<CosmosDbSettings>, CosmosDbSettingsValidator>();
            services.AddOptions<CosmosDbSettings>().ValidateOnStart();
            return services;
        }

        /// <summary>
        /// Lazy title-casing rules provider (required by <c>ITextSanitiser</c> for <c>SanitiseTitle</c>).
        /// Does not preload at host start — call <see cref="AddTitleCasingRulesWarmup"/> from hosts
        /// that sanitise titles on a hot path (Api, Indexer). Requires <see cref="AddRepositories"/>
        /// for <see cref="ILanguageTitleCasingRulesRepository"/>.
        /// </summary>
        public IServiceCollection AddTitleCasingRules()
        {
            services.TryAddSingleton<ITitleCasingRulesProviderFactory, TitleCasingRulesProviderFactory>();
            services.TryAddSingleton<IAsyncInstance<ITitleCasingRulesProvider>>(s =>
                new AsyncInstance<ITitleCasingRulesProvider>(
                    s.GetRequiredService<ITitleCasingRulesProviderFactory>()));
            return services;
        }

        /// <summary>
        /// Preloads title-casing rules at host start. Call only from Function apps that use
        /// <c>SanitiseTitle</c> (Api homepage/episode display, Indexer social posts).
        /// </summary>
        public IServiceCollection AddTitleCasingRulesWarmup()
        {
            return services.AddStartupWarmer<TitleCasingRulesStartupWarmer>();
        }

        public IServiceCollection AddEliminationTerms()
        {
            return services
                .AddSingleton<IEliminationTermsProviderFactory, EliminationTermsProviderFactory>()
                .AddSingleton<IAsyncInstance<IEliminationTermsProvider>>(s =>
                    new ExpiringEliminationTermsProvider(
                        s.GetRequiredService<IEliminationTermsProviderFactory>(),
                        s.GetService<TimeProvider>() ?? TimeProvider.System))
                .AddStartupWarmer<EliminationTermsStartupWarmer>();
        }

        public IServiceCollection AddFileRepository(string containerName = "",
            bool useEntityFolder = false)
        {
            return services
                .AddSingleton<IJsonSerializerOptionsProvider, JsonSerializerOptionsProvider>()
                .AddScoped<IFileRepositoryFactory, FileRepositoryFactory>()
                .AddScoped(x => x.GetService<IFileRepositoryFactory>()!.Create(containerName, useEntityFolder));
        }

        public IServiceCollection AddSafeFileWriter()
        {
            return services
                .AddScoped<ISafeFileEntityWriter, SafeFileEntityWriter>();
        }
    }
}
