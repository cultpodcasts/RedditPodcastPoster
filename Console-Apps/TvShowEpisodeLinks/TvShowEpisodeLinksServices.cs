using Microsoft.Extensions.DependencyInjection;
using RedditPodcastPoster.HboMax.Episodes;
using RedditPodcastPoster.HboMax.Extensions;
using RedditPodcastPoster.Persistence.Extensions;

namespace TvShowEpisodeLinks;

public static class TvShowEpisodeLinksServices
{
    public static IServiceCollection AddTvShowEpisodeLinksConsoleServices(this IServiceCollection services) =>
        services
            .AddLogging()
            .AddRepositories()
            .AddHboMaxServices()
            .AddScoped<IHboMaxEpisodeLinkResolver, HboMaxEpisodeLinkResolver>()
            .AddScoped<Processor>();
}
