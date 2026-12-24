using Microsoft.Extensions.DependencyInjection;
using RedditPodcastPoster.EpisodeLookup.Existence;
using RedditPodcastPoster.Persistence.Extensions;
using RedditPodcastPoster.PodcastServices.Apple.Extensions;
using RedditPodcastPoster.PodcastServices.Spotify.Extensions;
using RedditPodcastPoster.PodcastServices.YouTube.Configuration;
using RedditPodcastPoster.PodcastServices.YouTube.Extensions;

namespace RemovedContentReport;

public static class RemovedContentReportServices
{
    /// <summary>
    /// Cosmos repositories (only read here), the YouTube services under the CLI key and the Spotify / Apple
    /// exists-by-id check. No search, shortener, posting, resolver or enricher services are registered.
    /// </summary>
    public static IServiceCollection AddRemovedContentReportConsoleServices(this IServiceCollection services) =>
        services
            .AddLogging()
            .AddRepositories()
            .AddYouTubeServices(ApplicationUsage.Cli)
            .AddCatalogueExistenceCheck()
            .AddSpotifyEpisodeExistence()
            .AddAppleEpisodeExistence()
            .AddScoped<IYouTubeVideoStatusReader, YouTubeVideoStatusReader>()
            .AddScoped<RemovedContentReportProcessor>();
}
