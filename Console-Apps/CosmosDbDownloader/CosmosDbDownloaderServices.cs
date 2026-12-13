using Microsoft.Extensions.DependencyInjection;
using RedditPodcastPoster.Discovery.Extensions;
using RedditPodcastPoster.People.Extensions;
using RedditPodcastPoster.Persistence.Extensions;
using RedditPodcastPoster.PushSubscriptions.Extensions;
using RedditPodcastPoster.Subjects.Extensions;

namespace CosmosDbDownloader;

/// <summary>
/// Service registration for the CosmosDbDownloader console app, shared by Program.cs and the composition tests so a
/// repository missing from a new container (#1765) fails a unit test instead of the operator's first run.
/// </summary>
public static class CosmosDbDownloaderServices
{
    public static IServiceCollection AddCosmosDbDownloaderServices(this IServiceCollection services) =>
        services
            .AddRepositories()
            .AddPeopleServices()
            .AddSubjectServices()
            .AddDiscoveryRepository()
            .AddDiscoverySubmissionsRepository()
            .AddPushSubscriptionsRepository()
            .AddFileRepository(string.Empty, true)
            .AddSafeFileWriter()
            .AddSingleton<CosmosDbDownloader>();
}
