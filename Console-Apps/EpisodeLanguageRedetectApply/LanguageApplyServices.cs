using EpisodeLanguageRedetectReport;
using RedditPodcastPoster.Configuration.Extensions;
using Microsoft.Extensions.DependencyInjection;
using RedditPodcastPoster.Persistence.Extensions;
using RedditPodcastPoster.UrlSubmission.Languages;

namespace EpisodeLanguageRedetectApply;

public static class LanguageApplyServices
{
    /// <summary>
    /// Cosmos repositories (only read here), the report's classifier and an HTTP client for the curator PATCH route,
    /// which is the only write.
    /// </summary>
    public static IServiceCollection AddEpisodeLanguageRedetectApplyConsoleServices(this IServiceCollection services)
    {
        services.BindConfiguration<CuratorOptions>("curator");
        services.AddHttpClient<ICuratorEpisodeLanguageClient, CuratorEpisodeLanguageClient>();
        return services
            .AddLogging()
            .AddRepositories()
            .AddSingleton(TimeProvider.System)
            .AddSingleton<ICatalogueLanguageDetector, CatalogueLanguageDetector>()
            .AddScoped<LanguageRedetectClassifier>()
            .AddScoped<LanguageApplyProcessor>();
    }
}
