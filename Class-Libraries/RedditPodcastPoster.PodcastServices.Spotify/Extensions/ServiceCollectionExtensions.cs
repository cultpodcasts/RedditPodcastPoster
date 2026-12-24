using Microsoft.Extensions.DependencyInjection;
using RedditPodcastPoster.Configuration.Extensions;
using RedditPodcastPoster.EpisodeLookup.Existence;
using RedditPodcastPoster.DependencyInjection;
using RedditPodcastPoster.PodcastServices.Abstractions.Caches;
using RedditPodcastPoster.PodcastServices.Spotify.Client;
using RedditPodcastPoster.PodcastServices.Spotify.Configuration;
using RedditPodcastPoster.PodcastServices.Spotify.Enrichers;
using RedditPodcastPoster.PodcastServices.Spotify.Factories;
using RedditPodcastPoster.PodcastServices.Spotify.Finders;
using RedditPodcastPoster.PodcastServices.Spotify.Paginators;
using RedditPodcastPoster.PodcastServices.Spotify.Providers;
using RedditPodcastPoster.PodcastServices.Spotify.Resolvers;
using RedditPodcastPoster.PodcastServices.Spotify.Search;
using SpotifyAPI.Web;
using RedditPodcastPoster.PodcastServices.Abstractions.Enriching;
using RedditPodcastPoster.PodcastServices.Abstractions.Handlers;
using RedditPodcastPoster.Subjects.Extensions;

namespace RedditPodcastPoster.PodcastServices.Spotify.Extensions;

public static class ServiceCollectionExtensions
{
    extension(IServiceCollection services)
    {
        public IServiceCollection AddSpotifyClient()
        {
            return services
                .AddScoped<ISpotifyClientWrapper, SpotifyClientWrapper>()
                .AddScoped<ISpotifyClientFactory, SpotifyClientFactory>()
                .AddScoped<ISpotifyClientConfigFactory, SpotifyClientConfigFactory>()
                .AddScoped<IAsyncInstance<ISpotifyClient>>(s => 
                    new AsyncInstance<ISpotifyClient>(s.GetService<ISpotifyClientFactory>()!))
                .BindConfiguration<SpotifySettings>("spotify");
        }

        /// <summary>The exists-by-id source only (#1935): the client, no resolvers or enrichers.</summary>
        public IServiceCollection AddSpotifyEpisodeExistence()
        {
            return services
                .AddSpotifyClient()
                .AddScoped<ICatalogueExistenceSource, SpotifyEpisodeExistenceSource>();
        }

        public IServiceCollection AddSpotifyServices()
        {
            return services
                .AddSubjectServices()
                .AddSpotifyClient()
                .AddScoped<ISpotifyEpisodeProvider, SpotifyEpisodeProvider>()
                .AddScoped<ISpotifyEpisodeEnricher, SpotifyEpisodeEnricher>()
                .AddScoped<ISpotifyEnrichmentSideEffect, SpotifyExpensiveQuerySideEffect>()
                .AddScoped<ISpotifyPodcastEnricher, SpotifyPodcastEnricher>()
                .AddScoped<ISpotifyEpisodeTitleSearch, SpotifyEpisodeTitleSearch>()
                .AddScoped<ISpotifyEpisodeResolver, SpotifyEpisodeResolver>()
                .AddScoped<ISpotifyShowEpisodePages, SpotifyShowEpisodePages>()
                .AddScoped<IPodcastPassApiCacheSource>(sp =>
                    (IPodcastPassApiCacheSource)sp.GetRequiredService<ISpotifyShowEpisodePages>())
                .AddScoped<ISpotifyPodcastEpisodesProvider, SpotifyPodcastEpisodesProvider>()
                .AddScoped<IPodcastPassApiCacheSource>(sp =>
                    (IPodcastPassApiCacheSource)sp.GetRequiredService<ISpotifyPodcastEpisodesProvider>())
                .AddScoped<ISpotifyPodcastResolver, SpotifyPodcastResolver>()
                .AddScoped<ISpotifyQueryPaginator, SpotifyQueryPaginator>()
                .AddScoped<ISpotifyEpisodePaginatorFactory, SpotifyEpisodePaginatorFactory>()
                .AddSingleton<NullEpisodesLeadInPaginator>()
                .AddScoped<ISpotifySearchResultFinder, SpotifySearchResultFinder>()
                .AddScoped<ISpotifySearcher, SpotifySearcher>()
                .AddScoped<ISpotifyEpisodeRetrievalHandler, SpotifyEpisodeRetrievalHandler>();
        }
    }
}
