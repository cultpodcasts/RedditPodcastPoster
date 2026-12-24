using FluentAssertions;
using Moq;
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
        var factory = new Mock<IEliminationTermsProviderFactory>();
        factory.Setup(x => x.Create(It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => Mock.Of<IEliminationTermsProvider>());
        var time = new ManualTime();
        var sut = new ExpiringEliminationTermsProvider(factory.Object, time);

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

    private sealed class ManualTime : TimeProvider
    {
        private long _ticks;

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        public override long GetTimestamp() => _ticks;

        public void Advance(TimeSpan by) => _ticks += by.Ticks;
    }
}
