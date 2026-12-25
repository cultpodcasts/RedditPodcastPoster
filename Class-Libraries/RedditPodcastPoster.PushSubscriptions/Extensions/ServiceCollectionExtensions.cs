using Microsoft.Extensions.DependencyInjection;
using RedditPodcastPoster.Configuration.Extensions;
using RedditPodcastPoster.Persistence.Abstractions.Factories;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using RedditPodcastPoster.PushSubscriptions.Builders;
using RedditPodcastPoster.PushSubscriptions.Configuration;
using RedditPodcastPoster.PushSubscriptions.Dtos;
using RedditPodcastPoster.PushSubscriptions.Extensions;
using RedditPodcastPoster.PushSubscriptions.Models;
using RedditPodcastPoster.PushSubscriptions.Publishers;
using RedditPodcastPoster.PushSubscriptions.Repositories;
using WebPush;

namespace RedditPodcastPoster.PushSubscriptions.Extensions;

public static class ServiceCollectionExtensions
{
    extension(IServiceCollection services)
    {
        public IServiceCollection AddPushSubscriptionsRepository()
        {
            return services
                .AddSingleton<IPushSubscriptionRepository>(s =>
                {
                    var containerFactory = s.GetRequiredService<ICosmosDbContainerFactory>();
                    var logger = s.GetRequiredService<Microsoft.Extensions.Logging.ILogger<PushSubscriptionRepository>>();
                    return new PushSubscriptionRepository(containerFactory.CreatePushSubscriptionsContainer(), logger);
                })
                ;
        }

        public IServiceCollection AddDiscoveryReviewNotifications() =>
            services.BindConfiguration<DiscoveryReviewNotificationsOptions>(DiscoveryReviewNotificationsOptions.SectionName);

        public IServiceCollection AddPushSubscriptions()
        {
            return services
                .AddPushSubscriptionsRepository()
                // One for the host: a send that outlives its caller's wait is not cut off when the scope is disposed.
                .AddSingleton<IWebPushClient>(_ => new WebPushClient())
                .AddScoped<INotificationPublisher, NotificationPublisher>()
                .BindConfiguration<PushSubscriptionsOptions>("pushSubscriptions");
        }
    }
}
