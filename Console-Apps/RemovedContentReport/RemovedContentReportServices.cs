using Microsoft.Extensions.DependencyInjection;
using RedditPodcastPoster.Persistence.Extensions;
using RedditPodcastPoster.PodcastServices.YouTube.Configuration;
using RedditPodcastPoster.PodcastServices.YouTube.Extensions;

namespace RemovedContentReport;

public static class RemovedContentReportServices
{
    /// <summary>
    /// Cosmos repositories (only read here) and the YouTube services under the CLI key. No search, shortener,
    /// posting or lookup services are registered: the tool has no way to write to them.
    /// </summary>
    public static IServiceCollection AddRemovedContentReportConsoleServices(this IServiceCollection services) =>
        services
            .AddLogging()
            .AddRepositories()
            .AddYouTubeServices(ApplicationUsage.Cli)
            .AddScoped<IYouTubeVideoStatusReader, YouTubeVideoStatusReader>()
            .AddScoped<RemovedContentReportProcessor>();
}
