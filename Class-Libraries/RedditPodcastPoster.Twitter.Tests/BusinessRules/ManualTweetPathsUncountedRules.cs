using FluentAssertions;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using RedditPodcastPoster.Twitter.Posters;
using Xunit;

namespace RedditPodcastPoster.Twitter.Tests.BusinessRules;

/// <summary>
/// Characterisation (D6, #1992): the daily spend is reserved only in <see cref="Tweeter"/>. The sender that the two
/// manual paths (Api curator publish, Poster console targeted tweet) call directly records no spend. These tests pin
/// today's behaviour; the follow-on ticket that counts manual posts replaces them.
/// </summary>
public class ManualTweetPathsUncountedRules
{
    private static bool TakesSpendStore(Type type) =>
        type.GetConstructors().Any(c => c.GetParameters().Any(p => p.ParameterType == typeof(IXDailyPostSpendStore)));

    [Fact(DisplayName =
        "TweetPoster, the sender used directly by the manual publish and Poster paths, does not record daily X spend, because only Tweeter reserves a slot (D6: manual posts are deliberately uncounted).")]
    public void tweet_poster_does_not_take_the_daily_spend_store()
    {
        // Arrange
        var senderType = typeof(TweetPoster);

        // Act
        var takesStore = TakesSpendStore(senderType);

        // Assert
        takesStore.Should().BeFalse();
    }

    [Fact(DisplayName =
        "Tweeter, the automatic run, is the only X poster that reserves the daily spend slot.")]
    public void tweeter_takes_the_daily_spend_store()
    {
        // Arrange
        var runType = typeof(Tweeter);

        // Act
        var takesStore = TakesSpendStore(runType);

        // Assert
        takesStore.Should().BeTrue();
    }
}
