using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using Moq.AutoMock;
using RedditPodcastPoster.DependencyInjection;
using RedditPodcastPoster.Persistence.Extensions;
using RedditPodcastPoster.Persistence.Lookups;
using RedditPodcastPoster.Text.EliminationTerms;
using Xunit;

namespace RedditPodcastPoster.Persistence.Tests;

public class EliminationTermsExpiryRules
{
    [Fact(DisplayName =
        "The elimination terms are read again once they are five minutes old, so a changed term reaches a running " +
        "host without a restart, and are not read again before then.")]
    public async Task terms_are_re_read_after_their_lifetime()
    {
        // Arrange
        var mocker = new AutoMocker();
        mocker.GetMock<IEliminationTermsProviderFactory>()
            .Setup(x => x.Create(It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => Mock.Of<IEliminationTermsProvider>());
        var time = new ManualTime();
        mocker.Use<TimeProvider>(time);
        var sut = mocker.CreateInstance<ExpiringEliminationTermsProvider>();

        // Act
        var first = await sut.GetAsync();
        time.Advance(ExpiringEliminationTermsProvider.Lifetime - TimeSpan.FromSeconds(1));
        var stillFresh = await sut.GetAsync();
        time.Advance(TimeSpan.FromSeconds(1));
        var reread = await sut.GetAsync();

        // Assert
        stillFresh.Should().BeSameAs(first);
        reread.Should().NotBeSameAs(first);
    }

    [Fact(DisplayName =
        "A host's elimination terms come from the expiring provider, not one that keeps its first read for the life " +
        "of the host.")]
    public async Task the_registration_resolves_the_expiring_provider()
    {
        // Arrange
        var services = new ServiceCollection();
        services.AddEliminationTerms();
        services.AddSingleton(Mock.Of<IEliminationTermsProviderFactory>());
        await using var provider = services.BuildServiceProvider();

        // Act
        var instance = provider.GetRequiredService<IAsyncInstance<IEliminationTermsProvider>>();

        // Assert
        instance.Should().BeOfType<ExpiringEliminationTermsProvider>();
    }

    private sealed class ManualTime : TimeProvider
    {
        private long _ticks;

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        public override long GetTimestamp() => _ticks;

        public void Advance(TimeSpan by) => _ticks += by.Ticks;
    }
}
