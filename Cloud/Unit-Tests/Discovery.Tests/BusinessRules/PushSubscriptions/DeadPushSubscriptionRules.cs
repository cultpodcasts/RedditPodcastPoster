using System.Net;
using AutoFixture;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using RedditPodcastPoster.PushSubscriptions.Extensions;
using Microsoft.Extensions.Options;
using Moq;
using Moq.AutoMock;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using RedditPodcastPoster.PushSubscriptions.Configuration;
using RedditPodcastPoster.PushSubscriptions.Models;
using RedditPodcastPoster.PushSubscriptions.Publishers;
using WebPush;
using Xunit;
using StoredSubscription = RedditPodcastPoster.Models.Notifications.PushSubscription;
using WebPushSubscription = WebPush.PushSubscription;

namespace Discovery.Tests.BusinessRules.PushSubscriptions;

/// <summary>#2026 (part of #1777): what a push-service failure does to a stored subscription.</summary>
public class DeadPushSubscriptionRules
{
    private readonly DomainTestFixture _fixture = new();
    private readonly AutoMocker _mocker = new();
    private readonly StoredSubscription _failing;
    private readonly StoredSubscription _healthy;

    public DeadPushSubscriptionRules()
    {
        _failing = CreateSubscription();
        _healthy = CreateSubscription();
        _mocker.Use(Options.Create(_fixture.Create<PushSubscriptionsOptions>()));
        _mocker.GetMock<IPushSubscriptionRepository>()
            .Setup(x => x.GetAll())
            .Returns(new[] { _failing, _healthy }.ToAsyncEnumerable());
    }

    private StoredSubscription CreateSubscription() =>
        new(_fixture.Create<Uri>(), null, _fixture.Create<string>(), _fixture.Create<string>(),
            _fixture.Create<string>());

    private void FailingSubscriptionAnswers(HttpResponseMessage? response) =>
        _mocker.GetMock<IWebPushClient>()
            .Setup(x => x.SendNotificationAsync(
                It.Is<WebPushSubscription>(s => s.Endpoint == _failing.Endpoint.ToString()),
                It.IsAny<string>(), It.IsAny<VapidDetails>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new WebPushException(
                _fixture.Create<string>(),
                new WebPushSubscription(_failing.Endpoint.ToString(), _failing.P256Dh, _failing.Auth),
                response!));

    private Task Send() =>
        _mocker.CreateInstance<NotificationPublisher>()
            .SendDiscoveryNotification(_fixture.Create<DiscoveryNotification>());

    private void VerifyHealthySubscriptionWasSentTo() =>
        _mocker.GetMock<IWebPushClient>().Verify(x => x.SendNotificationAsync(
            It.Is<WebPushSubscription>(s => s.Endpoint == _healthy.Endpoint.ToString()),
            It.IsAny<string>(), It.IsAny<VapidDetails>(), It.IsAny<CancellationToken>()), Times.Once);

    [Theory(DisplayName =
        "When the push service answers 404 or 410 for a subscription, then that subscription is removed, " +
        "because it has expired, and the others are still sent to.")]
    [InlineData(HttpStatusCode.NotFound)]
    [InlineData(HttpStatusCode.Gone)]
    public async Task expired_subscription_is_removed(HttpStatusCode status)
    {
        // Arrange
        FailingSubscriptionAnswers(new HttpResponseMessage(status));

        // Act
        await Send();

        // Assert
        var repository = _mocker.GetMock<IPushSubscriptionRepository>();
        repository.Verify(x => x.Delete(_failing), Times.Once);
        repository.Verify(x => x.Delete(_healthy), Times.Never);
        VerifyHealthySubscriptionWasSentTo();
    }

    [Theory(DisplayName =
        "When the push service fails for any reason other than 404 or 410, then the subscription is kept, " +
        "because it may work on the next send, and the others are still sent to.")]
    [InlineData(HttpStatusCode.BadRequest)]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.TooManyRequests)]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    public async Task other_failures_keep_the_subscription(HttpStatusCode status)
    {
        // Arrange
        FailingSubscriptionAnswers(new HttpResponseMessage(status));

        // Act
        await Send();

        // Assert
        _mocker.GetMock<IPushSubscriptionRepository>()
            .Verify(x => x.Delete(It.IsAny<StoredSubscription>()), Times.Never);
        VerifyHealthySubscriptionWasSentTo();
    }

    [Fact(DisplayName =
        "When a push failure carries no response, then the subscription is kept and the others are still sent to, " +
        "because one failure must not stop the rest.")]
    public async Task failure_without_a_response_does_not_stop_the_others()
    {
        // Arrange
        FailingSubscriptionAnswers(null);

        // Act
        await Send();

        // Assert
        _mocker.GetMock<IPushSubscriptionRepository>()
            .Verify(x => x.Delete(It.IsAny<StoredSubscription>()), Times.Never);
        VerifyHealthySubscriptionWasSentTo();
    }

    [Fact(DisplayName =
        "When sending to a subscription fails on the network, then it is kept and the others are still sent to.")]
    public async Task network_failure_keeps_the_subscription()
    {
        // Arrange
        _mocker.GetMock<IWebPushClient>()
            .Setup(x => x.SendNotificationAsync(
                It.Is<WebPushSubscription>(s => s.Endpoint == _failing.Endpoint.ToString()),
                It.IsAny<string>(), It.IsAny<VapidDetails>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new HttpRequestException(_fixture.Create<string>()));

        // Act
        await Send();

        // Assert
        _mocker.GetMock<IPushSubscriptionRepository>()
            .Verify(x => x.Delete(It.IsAny<StoredSubscription>()), Times.Never);
        VerifyHealthySubscriptionWasSentTo();
    }

    [Fact(DisplayName =
        "When removing an expired subscription fails, then the remaining subscriptions are still sent to.")]
    public async Task failed_removal_does_not_stop_the_others()
    {
        // Arrange
        FailingSubscriptionAnswers(new HttpResponseMessage(HttpStatusCode.Gone));
        _mocker.GetMock<IPushSubscriptionRepository>()
            .Setup(x => x.Delete(_failing))
            .ThrowsAsync(new InvalidOperationException(_fixture.Create<string>()));

        // Act
        await Send();

        // Assert
        VerifyHealthySubscriptionWasSentTo();
    }

    [Fact(DisplayName =
        "The push client lives as long as the host, so a send still running when its scope is disposed is not cut off.")]
    public void push_client_is_a_singleton()
    {
        // Arrange
        var services = new ServiceCollection();

        // Act
        services.AddPushSubscriptions();

        // Assert
        services.Single(x => x.ServiceType == typeof(IWebPushClient)).Lifetime.Should().Be(ServiceLifetime.Singleton);
    }
}
