using Microsoft.Extensions.DependencyInjection;
using RedditPodcastPoster.Catalogue.Extensions;
using RedditPodcastPoster.Persistence.Extensions;
using RedditPodcastPoster.TheTvdb.Extensions;

namespace TvShowEpisodeListDiff;

public static class TvShowEpisodeListDiffServices
{
    /// <summary>The console's registrations: Cosmos repositories (read only here), TheTVDB client and the diff.</summary>
    public static IServiceCollection AddTvShowEpisodeListDiffConsoleServices(this IServiceCollection services) =>
        services
            .AddLogging()
            .AddRepositories()
            .AddTheTvdbClient()
            .AddTvShowEpisodeListDiff()
            .AddScoped<Processor>()
            .AddHttpClient();
}
