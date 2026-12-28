using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using RedditPodcastPoster.CloudflareRedirect.Services;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;

namespace RedditPodcastPoster.CloudflareRedirect.Extensions;

public static class ServiceCollectionExtensions
{
    /// <summary>
    /// Needs the api Worker options and identity (<c>AddEdgeApiClient</c>, <c>AddApiWorkerManagedIdentity</c>) and
    /// the repositories.
    /// </summary>
    public static IServiceCollection AddRedirectServices(this IServiceCollection services)
    {
        services.TryAddSingleton(TimeProvider.System);
        services.AddHttpClient<ApiWorkerRedirectStore>();
        return services
            .AddScoped<IRedirectStore>(s => new RecentWritesRedirectStore(
                s.GetRequiredService<ApiWorkerRedirectStore>(),
                s.GetRequiredService<IRecentRedirectStore>(),
                s.GetRequiredService<TimeProvider>(),
                s.GetRequiredService<ILogger<RecentWritesRedirectStore>>()))
            .AddScoped<IRedirectService, RedirectService>();
    }
}
