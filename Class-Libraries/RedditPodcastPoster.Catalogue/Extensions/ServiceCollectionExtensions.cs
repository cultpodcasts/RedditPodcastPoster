using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using RedditPodcastPoster.Catalogue.Authority;
using RedditPodcastPoster.Catalogue.Authority.Imdb;
using RedditPodcastPoster.Catalogue.Episodes;
using RedditPodcastPoster.Catalogue.Identity;
using RedditPodcastPoster.Catalogue.Podcasts;
using RedditPodcastPoster.Catalogue.TvShows;
using RedditPodcastPoster.TheTvdb.Extensions;
using RedditPodcastPoster.Tmdb.Extensions;

namespace RedditPodcastPoster.Catalogue.Extensions;

public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddCatalogueServices(this IServiceCollection services)
    {
        services.AddHttpClient<IImdbSuggestionClient, ImdbSuggestionClient>(client =>
        {
            client.BaseAddress = ImdbSuggestionClient.BaseAddress;
            client.Timeout = TimeSpan.FromSeconds(10);
            client.DefaultRequestHeaders.UserAgent.ParseAdd("cultpodcasts-catalogue/1.0 (+https://cultpodcasts.com)");
        });
        return services
            .AddTmdbClient()
            .AddTheTvdbClient()
            .AddScoped<ICatalogueAuthorityLookup, CatalogueAuthorityLookup>()
            .AddScoped<ICatalogueAuthorityPreviewer, CatalogueAuthorityPreviewer>()
            .AddScoped<ICatalogueIdentityEnricher, CatalogueIdentityEnricher>()
            .AddScoped<IIdentityMetadataEnricher, IdentityMetadataEnricher>()
            .AddScoped<IEpisodeProvider, EpisodeProvider>()
            .AddSingleton<IFoundEpisodeFilter, FoundEpisodeFilter>()
            .AddScoped<IEpisodeResolver, EpisodeResolver>()
            .AddSingleton<IPodcastFilter, PodcastFilter>()
            .AddScoped<IPodcastFactory, PodcastFactory>();
    }

    /// <summary>
    /// The read-only TV episode-list diff (RPP #1673 slice a). Needs <c>AddTheTvdbClient</c> and the repositories. Registered by the TvShowEpisodeListDiff console only, not by <see cref="AddCatalogueServices"/>.
    /// </summary>
    public static IServiceCollection AddTvShowEpisodeListDiff(this IServiceCollection services)
    {
        services.TryAddSingleton(TimeProvider.System);
        return services.AddScoped<ITvShowEpisodeListDiff, TvShowEpisodeListDiff>();
    }
}
