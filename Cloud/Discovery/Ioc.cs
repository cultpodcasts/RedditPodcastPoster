using RedditPodcastPoster.EpisodeLookup.Extensions;
using Microsoft.Azure.Cosmos;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using Azure;
using Azure.Diagnostics;
using Discovery.Models;
using Discovery.Services;
using iTunesSearch.Library;
using RedditPodcastPoster.Cloudflare.Extensions;
using RedditPodcastPoster.Configuration.Extensions;
using RedditPodcastPoster.ContentPublisher.Extensions;
using RedditPodcastPoster.ContentPublisher.Publishers;
using RedditPodcastPoster.Discovery;
using RedditPodcastPoster.Discovery.Extensions;
using RedditPodcastPoster.Episodes.Extensions;
using RedditPodcastPoster.Persistence.Abstractions.Factories;
using RedditPodcastPoster.Persistence.Extensions;
using RedditPodcastPoster.PodcastServices.Abstractions;
using RedditPodcastPoster.PodcastServices.Abstractions.Clients;
using RedditPodcastPoster.PodcastServices.Clients;
using RedditPodcastPoster.PodcastServices.YouTube.Configuration;
using RedditPodcastPoster.PushSubscriptions.Extensions;
using RedditPodcastPoster.People.Extensions;
using RedditPodcastPoster.Subjects.Extensions;

namespace Discovery;

public static class Ioc
{
    public static void ConfigureServices(IServiceCollection serviceCollection)
    {
        serviceCollection
            .AddEpisodesDomain().AddEpisodeLookup()
            .AddRepositories()
            .AddSubjectServices()
            .AddCachedSubjectProvider()
            .AddPeopleServices()
            .AddDiscovery(ApplicationUsage.Discover)
            .AddScoped<Container>(s => s.GetRequiredService<ICosmosDbContainerFactory>().CreateActivitiesContainer())
            .AddScoped<IActivityMarshaller, ActivityMarshaller>()
            .AddScoped<IRemoteClient, RemoteClient>()
            .AddScoped(s => new iTunesSearchManager())
            .AddPushSubscriptions()
            .AddDiscoveryReviewNotifications()
            .AddScoped<IDiscoveryReviewOverdueSweeper, DiscoveryReviewOverdueSweeper>()
            .AddContentPublishing()
            .AddDiscoverySubmissionsRepository()
            .AddScoped<IDiscoveryBadgeRefresher, DiscoveryBadgeRefresher>()
            .AddCloudflareClients()
            .AddHttpClient()
            .BindConfiguration<DiscoverOptions>("discover")
            .BindConfiguration<MemoryProbeOptions>("memoryProbe")
            .AddSingleton<IValidateOptions<DiscoverOptions>, DiscoverOptionsValidator>()
            .AddSingleton<IMemoryProbeOrchestrator, MemoryProbeOrchestrator>()
            .AddScoped<IDiscoveryLookbackResolver, DiscoveryLookbackResolver>()
            .AddScoped<IDiscoveryScheduleProvider, DiscoveryScheduleProvider>();

        serviceCollection.TryAddSingleton(TimeProvider.System);
        serviceCollection.AddOptions<DiscoverOptions>().ValidateOnStart();
    }
}
