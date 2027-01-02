using Microsoft.Extensions.DependencyInjection;
using RedditPodcastPoster.ContentPublisher.Publishers;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;

namespace RedditPodcastPoster.ContentPublisher.Extensions;

public static class DiscoveryBadgeServiceCollectionExtensions
{
    private const string Unpublished = "discovery-badges-unpublished";

    /// <summary>
    /// For the host that writes submissions, identity holds and late-upload holds (#2261, #2308): wraps the stores so each write republishes the
    /// badge data. Call after the stores and <c>AddContentPublishing</c> are registered.
    /// </summary>
    public static IServiceCollection AddDiscoveryBadgePublishingOnWrite(this IServiceCollection services)
    {
        services.Decorate<IDiscoverySubmissionsRepository>((inner, publisher) =>
            new BadgePublishingDiscoverySubmissionsRepository(inner, publisher));
        services.Decorate<IDiscoveryIdentityHoldStore>((inner, publisher) =>
            new BadgePublishingDiscoveryIdentityHoldStore(inner, publisher));
        services.Decorate<ILateUploadHoldStore>((inner, publisher) =>
            new BadgePublishingLateUploadHoldStore(inner, publisher));
        return services;
    }

    private static void Decorate<TService>(this IServiceCollection services,
        Func<TService, IDiscoveryBadgePublisher, TService> decorate) where TService : class
    {
        var registered = services.Last(x => x.ServiceType == typeof(TService) && !x.IsKeyedService);
        var factory = registered.ImplementationFactory ??
                      throw new InvalidOperationException($"{typeof(TService).Name} must be registered by factory.");
        services.Remove(registered);
        services.AddKeyedSingleton<TService>(Unpublished, (s, _) => (TService) factory(s));
        // Scoped, because the publisher's R2 client is.
        services.AddScoped<TService>(s => decorate(
            s.GetRequiredKeyedService<TService>(Unpublished),
            s.GetRequiredService<IDiscoveryBadgePublisher>()));
    }
}
