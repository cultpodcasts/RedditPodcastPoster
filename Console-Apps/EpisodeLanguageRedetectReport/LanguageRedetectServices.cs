using Microsoft.Extensions.DependencyInjection;
using RedditPodcastPoster.Persistence.Extensions;
using RedditPodcastPoster.UrlSubmission.Languages;

namespace EpisodeLanguageRedetectReport;

public static class LanguageRedetectServices
{
    /// <summary>
    /// Cosmos repositories (only read here) and the pure catalogue language detector. No search, shortener,
    /// posting, lookup or URL-submission services are registered: the tool has no way to write to them.
    /// </summary>
    public static IServiceCollection AddEpisodeLanguageRedetectReportConsoleServices(this IServiceCollection services) =>
        services
            .AddLogging()
            .AddRepositories()
            .AddSingleton<ICatalogueLanguageDetector, CatalogueLanguageDetector>()
            .AddScoped<LanguageRedetectReportProcessor>();
}
