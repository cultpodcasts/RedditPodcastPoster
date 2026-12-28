using FluentAssertions;
using RedditPodcastPoster.Twitter.Configuration;
using RedditPodcastPoster.Twitter.Posters;

namespace RedditPodcastPoster.Twitter.Tests.BusinessRules;

public class XPostDailyCapsRules
{
    private static TwitterOptions Options(int reserve) =>
        new() { DailyBudgetDollars = 0.60m, UrlPostCostDollars = 0.20m, HeroReserveSlots = reserve };

    [Theory(DisplayName =
        "A non-hero may use the daily cap less the hero reserve, never below zero, and a negative reserve counts as none.")]
    [InlineData(0, 3)]
    [InlineData(1, 2)]
    [InlineData(9, 0)]
    [InlineData(-2, 3)]
    public void non_hero_cap(int reserve, int expected)
    {
        // Arrange
        var options = Options(reserve);

        // Act
        var cap = XPostDailyCaps.NonHero(options);

        // Assert
        cap.Should().Be(expected);
    }

    [Fact(DisplayName =
        "Posts already made today use up the budget, so only the items at the head of the queue that fit what is left are marked as fitting.")]
    public void spent_posts_reduce_what_fits()
    {
        // Arrange
        var options = Options(0);

        // Act
        var fits = XPostDailyCaps.Fits([false, false, false], postsToday: 1, options);

        // Assert
        fits.Should().Equal(true, true, false);
    }

    [Fact(DisplayName =
        "Reserved slots are open to heroes only, so a hero fits where a non-hero does not.")]
    public void reserve_is_for_heroes()
    {
        // Arrange
        var options = Options(1);

        // Act
        var fits = XPostDailyCaps.Fits([true, false, false], postsToday: 1, options);

        // Assert
        fits.Should().Equal(true, false, false);
    }

    [Fact(DisplayName = "When the day's count cannot be trusted to have room, nothing fits.")]
    public void full_day_fits_nothing()
    {
        // Arrange
        var options = Options(0);

        // Act
        var fits = XPostDailyCaps.Fits([true, false], postsToday: int.MaxValue, options);

        // Assert
        fits.Should().Equal(false, false);
    }
}
