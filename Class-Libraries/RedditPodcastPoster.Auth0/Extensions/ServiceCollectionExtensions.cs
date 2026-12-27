using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using RedditPodcastPoster.Auth0.Clients;
using RedditPodcastPoster.Auth0.Configuration;
using RedditPodcastPoster.Auth0.Factories;
using RedditPodcastPoster.Auth0.Validators;
using RedditPodcastPoster.Auth0.Warmup;
using RedditPodcastPoster.Configuration.Extensions;
using RedditPodcastPoster.DependencyInjection;

namespace RedditPodcastPoster.Auth0.Extensions;

public static class ServiceCollectionExtensions
{
    extension(IServiceCollection services)
    {
        public IServiceCollection AddAuth0Client()
        {
            services.TryAddSingleton(TimeProvider.System);
            return services
                .AddSingleton<IAuth0ClientTokenCache, Auth0ClientTokenCache>()
                .AddScoped<IAuth0Client, Auth0Client>()
                .BindConfiguration<Auth0Options>("auth0client");
        }

        public IServiceCollection AddAuth0Validation()
        {
            services
                .AddSingleton<ISigningKeysFactory, SigningKeysFactory>()
                .AddSingleton<IAsyncInstance<ICollection<SecurityKey>?>>(x =>
                    new AsyncInstance<ICollection<SecurityKey>?>(x.GetService<ISigningKeysFactory>()!))
                .AddSingleton<IAuth0TokenValidator, Auth0TokenValidator>()
                .AddStartupWarmer<Auth0SigningKeysStartupWarmer>()
                .BindConfiguration<Auth0ValidationOptions>("auth0")
                .AddSingleton<IValidateOptions<Auth0ValidationOptions>, Auth0ValidationOptionsValidator>();
            services.AddOptions<Auth0ValidationOptions>().ValidateOnStart();
            return services;
        }
    }
}
