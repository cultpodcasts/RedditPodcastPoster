using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using RedditPodcastPoster.Auth0.Extensions;
using RedditPodcastPoster.EdgeApi.Identity;
using RedditPodcastPoster.Configuration.Extensions;
using RedditPodcastPoster.EdgeApi.Clients;
using RedditPodcastPoster.EdgeApi.Configuration;
using RedditPodcastPoster.EdgeApi.Extensions;
using RedditPodcastPoster.EdgeApi.Heroes;
using RedditPodcastPoster.PodcastServices.Abstractions.Heroes;

namespace RedditPodcastPoster.EdgeApi.Extensions;

public static class ServiceCollectionExtensions
{
    /// <summary>
    /// Azure Functions only (Api, Indexer): use the user-assigned managed identity for the api Worker when
    /// <c>entra:Scope</c> is set (RPP #1918). Consoles must not call this; see <see cref="AddHeroCurationAzureCliSignIn"/>.
    /// </summary>
    public static IServiceCollection AddApiWorkerManagedIdentity(this IServiceCollection services)
    {
        services.BindConfiguration<EntraOptions>("entra");
        services.TryAddSingleton<IManagedIdentityCredentialFactory, ManagedIdentityCredentialFactory>();
        services.Replace(ServiceDescriptor.Singleton<IApiWorkerIdentityToken, ManagedIdentityApiWorkerToken>());
        return services;
    }

    /// <summary>
    /// Consoles that promote hero episodes (Index, SubmitUrl): the hero calls carry the developer's Azure CLI
    /// Entra token (RPP #2023). Call after <see cref="AddEdgeApiClient"/>. Only <see cref="IApiClient"/> gets it:
    /// <see cref="IApiWorkerIdentityToken"/> stays as it was, so search writes keep their Auth0 client.
    /// </summary>
    public static IServiceCollection AddHeroCurationAzureCliSignIn(this IServiceCollection services)
    {
        services.BindConfiguration<EntraOptions>("entra");
        services.TryAddSingleton<IAzureCliCredentialFactory, AzureCliCredentialFactory>();
        services.TryAddSingleton<AzureCliApiWorkerToken>();
        services.AddHttpClient<IApiClient, ApiClient>()
            .AddTypedClient<IApiClient>((httpClient, provider) => ActivatorUtilities.CreateInstance<ApiClient>(
                provider, httpClient, provider.GetRequiredService<AzureCliApiWorkerToken>()));
        return services;
    }

    public static IServiceCollection AddEdgeApiClient(
        this IServiceCollection services,
        bool bypassCertificateValidation)
    {
        services.AddAuth0Client();
        services.TryAddSingleton<IApiWorkerIdentityToken, NoApiWorkerIdentityToken>();
        services.BindConfiguration<ApiOptions>("api");
        services.AddScoped<IApiClient, ApiClient>();
        services.AddScoped<IHeroEpisodePromoter, EdgeHeroEpisodePromoter>();
        services.AddScoped<IHeroEpisodeReader, EdgeHeroEpisodeReader>();
        if (bypassCertificateValidation)
        {
            services.AddHttpClient<IApiClient, ApiClient>()
                .ConfigurePrimaryHttpMessageHandler(() =>
                {
                    return new HttpClientHandler
                    {
                        ServerCertificateCustomValidationCallback = (m, c, ch, e) => true
                    };
                });
        }
        else
        {
            services.AddHttpClient<IApiClient, ApiClient>();
        }

        return services;
    }
}
