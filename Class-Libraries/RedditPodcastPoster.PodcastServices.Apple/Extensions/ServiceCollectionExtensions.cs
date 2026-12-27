using Microsoft.Extensions.DependencyInjection;
using RedditPodcastPoster.EpisodeLookup.Existence;
using RedditPodcastPoster.DependencyInjection;
using RedditPodcastPoster.PodcastServices.Abstractions.Caches;
using RedditPodcastPoster.PodcastServices.Apple.Clients;
using RedditPodcastPoster.PodcastServices.Apple.Enrichers;
using RedditPodcastPoster.PodcastServices.Apple.Handlers;
using RedditPodcastPoster.PodcastServices.Apple.Providers;
using RedditPodcastPoster.PodcastServices.Apple.Resolvers;
using RedditPodcastPoster.PodcastServices.Apple.Warmup;
using RedditPodcastPoster.PodcastServices.Abstractions.Handlers;
using RedditPodcastPoster.Subjects.Extensions;

namespace RedditPodcastPoster.PodcastServices.Apple.Extensions;

public static class ServiceCollectionExtensions
{
    /// <summary>The exists-by-id source only (#1935): the amp-api client, no resolvers or enrichers.</summary>
    public static IServiceCollection AddAppleEpisodeExistence(this IServiceCollection services)
    {
        return services
            .AddHttpClient()
            .AddSingleton<IAppleBearerTokenProvider, AppleBearerTokenProvider>()
            .AddSingleton<IApplePodcastHttpClientFactory, ApplePodcastHttpClientFactory>()
            .AddSingleton<IAsyncInstance<HttpClient>>(x =>
                new AsyncInstance<HttpClient>(x.GetService<IApplePodcastHttpClientFactory>()!))
            .AddScoped<ICatalogueExistenceSource, AppleEpisodeExistenceSource>();
    }

    public static IServiceCollection AddAppleServices(this IServiceCollection services)
    {
        return services
            .AddSubjectServices()
            .AddScoped<IAppleEpisodeEnricher, AppleEpisodeEnricher>()
            .AddScoped<IApplePodcastResolver, ApplePodcastResolver>()
            .AddScoped<IEnrichedApplePodcastResolver, EnrichedApplePodcastResolver>()
            .AddScoped<IAppleEpisodeResolver, AppleEpisodeResolver>()
            .AddScoped<IApplePodcastEnricher, ApplePodcastEnricher>()
            .AddScoped<IApplePodcastService, ApplePodcastService>()
            .AddScoped<IAppleEpisodeProvider, AppleEpisodeProvider>()
            .AddScoped<ICachedApplePodcastService, CachedApplePodcastService>()
            .AddScoped<IPodcastPassApiCacheSource>(sp =>
                (IPodcastPassApiCacheSource)sp.GetRequiredService<ICachedApplePodcastService>())
            .AddScoped<IAppleShowEpisodePages, AppleShowEpisodePages>()
            .AddScoped<IPodcastPassApiCacheSource>(sp =>
                (IPodcastPassApiCacheSource)sp.GetRequiredService<IAppleShowEpisodePages>())
            .AddScoped<IAppleCatalogueLookup, AppleCatalogueLookup>()
            .AddScoped<IPodcastPassApiCacheSource>(sp =>
                (IPodcastPassApiCacheSource)sp.GetRequiredService<IAppleCatalogueLookup>())
            .AddSingleton<IAppleBearerTokenProvider, AppleBearerTokenProvider>()
            .AddSingleton<IApplePodcastHttpClientFactory, ApplePodcastHttpClientFactory>()
            .AddSingleton<IAsyncInstance<HttpClient>>(x => 
                new AsyncInstance<HttpClient>(x.GetService<IApplePodcastHttpClientFactory>()!))
            .AddStartupWarmer<AppleHttpClientStartupWarmer>()
            .AddScoped<IAppleEpisodeRetrievalHandler, AppleEpisodeRetrievalHandler>();
    }
}
