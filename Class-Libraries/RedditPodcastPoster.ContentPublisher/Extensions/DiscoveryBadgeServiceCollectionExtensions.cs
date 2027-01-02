using Microsoft.Extensions.DependencyInjection;
using RedditPodcastPoster.ContentPublisher.Publishers;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;

namespace RedditPodcastPoster.ContentPublisher.Extensions;

public static class DiscoveryBadgeServiceCollectionExtensions
{
    private const string Unpublished = "discovery-badges-unpublished";

    /// <summary>
    /// For the host that writes submissions and identity holds (#2261): wraps both stores so each write republishes the
    /// badge data. Call after the stores and <c>AddContentPublishing</c> are registered.
    /// </summary>
    public static IServiceCollection AddDiscoveryBadgePublishingOnWrite(this IServiceCollection services)
    {
        services.Decorate<IDiscoverySubmissionsRepository>((inner, publisher) =>
            new BadgePublishingDiscoverySubmissionsRepository(inner, publisher));
        services.Decorate<IDiscoveryIdentityHoldStore>((inner, publisher) =>
            new BadgePublishingDiscoveryIdentityHoldStore(inner, publisher));
        return services;
    }

    /// <summary>
    /// For the host that writes staged submissions (#2331): each write republishes the badge data, and a new item is
    /// reported to <see cref="IStagedSubmissionWaitingNotifier"/> when one is registered.
    /// </summary>
    public static IServiceCollection AddStagedSubmissionBadgePublishingOnWrite(this IServiceCollection services)
    {
        var registered = services.Last(x => x.ServiceType == typeof(IStagedSubmissionRepository) && !x.IsKeyedService);
        var factory = registered.ImplementationFactory ??
                      throw new InvalidOperationException("IStagedSubmissionRepository must be registered by factory.");
        services.Remove(registered);
        services.AddKeyedSingleton<IStagedSubmissionRepository>(Unpublished,
            (s, _) => (IStagedSubmissionRepository) factory(s));
        services.AddScoped<IStagedSubmissionRepository>(s => new BadgePublishingStagedSubmissionRepository(
            s.GetRequiredKeyedService<IStagedSubmissionRepository>(Unpublished),
            s.GetRequiredService<IDiscoveryBadgePublisher>(),
            s.GetService<IStagedSubmissionWaitingNotifier>()));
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
