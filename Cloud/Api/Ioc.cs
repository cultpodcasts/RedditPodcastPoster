using RedditPodcastPoster.ContentPublisher.Publishers;
using RedditPodcastPoster.EpisodeLookup.Extensions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Api.Configuration;
using Api.Extensions;
using Api.Factories;
using Api.Services;
using Api.Services.Catalogue;
using Api.Services.Podcasts;
using Api.Services.Discovery;
using Api.Services.SubmitUrl;
using Azure.Diagnostics;
using iTunesSearch.Library;
using RedditPodcastPoster.Auth0.Extensions;
using RedditPodcastPoster.Bluesky.Extensions;
using RedditPodcastPoster.Cloudflare.Extensions;
using RedditPodcastPoster.CloudflareRedirect.Extensions;
using RedditPodcastPoster.Catalogue.Extensions;
using RedditPodcastPoster.SocialPosting.Extensions;
using RedditPodcastPoster.Configuration.Extensions;
using RedditPodcastPoster.Configuration.Options;
using RedditPodcastPoster.ContentPublisher.Extensions;
using RedditPodcastPoster.Discovery.Extensions;
using RedditPodcastPoster.Discovery.Services;
using RedditPodcastPoster.EdgeApi.Extensions;
using RedditPodcastPoster.EntitySearchIndexer.Extensions;
using RedditPodcastPoster.Episodes.Extensions;
using RedditPodcastPoster.Indexing.Extensions;
using RedditPodcastPoster.People.Extensions;
using RedditPodcastPoster.Persistence.Extensions;
using RedditPodcastPoster.PodcastServices.Apple.Extensions;
using RedditPodcastPoster.PodcastServices.Extensions;
using RedditPodcastPoster.PodcastServices.Spotify.Extensions;
using RedditPodcastPoster.PodcastServices.YouTube.Configuration;
using RedditPodcastPoster.PodcastServices.YouTube.Extensions;
using RedditPodcastPoster.PushSubscriptions.Extensions;
using RedditPodcastPoster.Subjects.Extensions;
using RedditPodcastPoster.Text.Extensions;
using RedditPodcastPoster.Twitter.Extensions;
using RedditPodcastPoster.UrlShortening.Extensions;
using RedditPodcastPoster.UrlSubmission.Extensions;
using RedditPodcastPoster.UrlSubmission.Staging;

namespace Api;

public static class Ioc
{
    public static void ConfigureServices(IServiceCollection serviceCollection)
    {
        serviceCollection
            .AddEpisodesDomain().AddEpisodeLookup()
            .AddRepositories()
            .AddTitleCasingRulesWarmup()
            .AddTextSanitiser()
            .AddYouTubeServices(ApplicationUsage.Api)
            .AddSpotifyServices()
            .AddAppleServices()
            .AddPodcastServices()
            .AddEdgeApiClient(bypassCertificateValidation: false)
            .AddApiWorkerManagedIdentity()
            .AddCatalogueServices()
            .AddSocialPostingServices()
            .AddRemoteClient()
            .AddScoped(s => new iTunesSearchManager())
            .AddSubjectServices()
            .AddSubjectProvider()
            .AddPeopleServices()
            .AddUrlSubmission()
            .AddScoped<IStagedSubmissionSearchUploader, StagedSubmissionSearchUploader>()
            .AddDiscoveryRepository()
            .AddDiscoverySubmissionsRepository()
            .AddSingleton<IDiscoveryResultDeduplicator, DiscoveryResultDeduplicator>()
            .AddScoped<IDiscoveryResultsService, DiscoveryResultsService>()
            .AddScoped<IStagedDiscoveryCardReader, StagedDiscoveryCardReader>()
            .AddIndexer()
            .AddEliminationTerms()
            .AddContentPublishing()
            .AddDiscoveryBadgePublishingOnWrite()
            .AddStagedSubmissionBadgePublishingOnWrite()
            .AddScoped<IStagedSubmissionWaitingNotifier, StagedSubmissionWaitingNotifier>()
            .AddTwitterServices()
            .AddBlueskyServices()
            .AddCloudflareClients()
            .AddShortnerServices()
            .AddRedirectServices()
            .AddScoped<ICatalogueNameRedirectGuard, CatalogueNameRedirectGuard>()
            // #1792: replaces AddUrlSubmission's no-op default so URL-submit creates read the redirect store (Api only).
            .AddScoped<RedditPodcastPoster.UrlSubmission.Services.ICatalogueParentNameGuard, CatalogueParentNameGuardAdapter>()
            .AddPushSubscriptions()
            .AddScoped<IClientPrincipalFactory, ClientPrincipalFactory>()
            .AddAuth0Validation()
            .AddNonPodcastScrapers()
            .AddHttpClient()
            .AddEpisodeSearchIndexerService()
            .AddApiEpisodes()
            .AddApiProposals()
            .AddApiPodcasts()
            .AddApiTvShows()
            .AddApiNews()
            .AddApiFilms()
            .AddApiPeople()
            .AddApiSubjects()
            .AddApiPublic()
            .AddApiHomepage()
            .AddApiPushSubscriptions()
            .AddApiSearchIndex()
            .AddApiSubmitUrl()
            .AddApiDiscovery()
            .AddApiDiscoverySchedule()
            .AddApiXPostOrder()
            .AddApiSupportedLanguages()
            .AddApiEliminationTerms()
            .AddApiTitleCasingRules()
            .BindConfiguration<HostingOptions>("hosting")
            .AddApiDiscoveryReviewNotifications()
            .BindConfiguration<IndexerOptions>("indexer")
            .BindConfiguration<MemoryProbeOptions>("memoryProbe")
            .AddSingleton<IValidateOptions<HostingOptions>, HostingOptionsValidator>()
            .AddSingleton<IMemoryProbeOrchestrator, MemoryProbeOrchestrator>()
            .AddPostingCriteria()
            .AddUtcJsonDateTimes();

        serviceCollection.AddOptions<HostingOptions>().ValidateOnStart();
    }
}
