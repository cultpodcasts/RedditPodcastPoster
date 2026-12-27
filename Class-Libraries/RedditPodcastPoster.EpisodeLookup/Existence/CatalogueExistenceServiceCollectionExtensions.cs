using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace RedditPodcastPoster.EpisodeLookup.Existence;

public static class CatalogueExistenceServiceCollectionExtensions
{
    /// <summary>
    /// The exists-by-id use case only: no planner, executor or miss memory. Each platform adds its own
    /// <see cref="ICatalogueExistenceSource"/>.
    /// </summary>
    public static IServiceCollection AddCatalogueExistenceCheck(this IServiceCollection services)
    {
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<ICatalogueRequestGuard, CatalogueRequestGuard>();
        services.AddOptions<EpisodeLookupOptions>();
        services.TryAddScoped<ICatalogueExistenceCheck, CatalogueExistenceCheck>();
        return services;
    }
}
