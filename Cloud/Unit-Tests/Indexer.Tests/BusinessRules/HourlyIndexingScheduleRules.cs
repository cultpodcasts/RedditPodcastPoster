using AutoFixture;
using Azure;
using Azure.Diagnostics;
using FluentAssertions;
using Indexer.Activities;
using Indexer.Services;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Extensions.Options;
using Moq;
using Moq.AutoMock;
using RedditPodcastPoster.Configuration.Options;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.PodcastServices.Abstractions.Models;
using RedditPodcastPoster.PodcastServices.Abstractions.Updaters;
using Xunit;

namespace Indexer.Tests.BusinessRules;

public class HourlyIndexingScheduleRules
{
    private const int IndexPasses = 4;
    private const int DaysToEnumerate = 8;
    private const int HoursPerDay = 24;

    private readonly Fixture _fixture = new();

    /// <summary>
    /// A fixed rotation-day-0 midnight, so results never depend on the run date. 360 days after the
    /// rotation origin is late December, so the eight enumerated days cross a year end.
    /// </summary>
    private static DateTime ScheduleOriginUtc =>
        HourlyIndexingSchedule.ExpensiveYouTubeRotationOriginUtc.AddDays(360);

    private static IEnumerable<DateTime> EveryHourOfEightDays()
    {
        var origin = ScheduleOriginUtc;
        for (var day = 0; day < DaysToEnumerate; day++)
        {
            for (var hour = 0; hour < HoursPerDay; hour++)
            {
                yield return origin.AddDays(day).AddHours(hour);
            }
        }
    }

    private static IReadOnlyList<(DateTime Utc, HourlyIndexingSchedule.PassPlan Plan)> AllPlans()
    {
        return EveryHourOfEightDays()
            .SelectMany(utc => HourlyIndexingSchedule.For(utc).Select(plan => (utc, plan)))
            .ToList();
    }

    [Fact(DisplayName =
        "Every batch runs once every two hours: for each batch, 12 runs per UTC day across eight consecutive days.")]
    public void every_batch_runs_once_every_two_hours()
    {
        // Arrange
        var plans = AllPlans();

        // Act
        var runsPerBatchPerDay = Enumerable.Range(1, IndexPasses)
            .Select(batch => plans
                .Where(row => row.Plan.Pass == batch)
                .GroupBy(row => row.Utc.Date)
                .Select(g => g.Count())
                .ToArray())
            .ToArray();

        // Assert
        plans.Should().HaveCount(DaysToEnumerate * HoursPerDay * 2);
        foreach (var perDayCounts in runsPerBatchPerDay)
        {
            perDayCounts.Should().HaveCount(DaysToEnumerate);
            perDayCounts.Should().OnlyContain(count => count == 12);
        }
    }

    [Fact(DisplayName =
        "Every batch gets Spotify discovery on every run, because IndexSpotify is always true on the hour's schedule.")]
    public void every_batch_gets_spotify_discovery_on_every_run()
    {
        // Arrange
        var plans = AllPlans();

        // Act
        var batchesWithoutDiscovery = Enumerable.Range(1, IndexPasses)
            .Where(batch => !plans.Any(row => row.Plan.Pass == batch && row.Plan.IndexSpotify))
            .ToArray();

        // Assert
        plans.Should().OnlyContain(row => row.Plan.IndexSpotify);
        batchesWithoutDiscovery.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "Every batch is allowed expensive Spotify queries exactly twice every 24 hours (Jon 2b).")]
    public void every_batch_gets_expensive_spotify_exactly_twice_per_day()
    {
        // Arrange
        var plans = AllPlans();

        // Act
        var expensiveCountsPerBatchPerDay = Enumerable.Range(1, IndexPasses)
            .SelectMany(batch => plans
                .Where(row => row.Plan.Pass == batch)
                .GroupBy(row => row.Utc.Date)
                .Select(g => (batch, day: g.Key, count: g.Count(row => row.Plan.ExpensiveSpotify))))
            .ToArray();

        // Assert
        expensiveCountsPerBatchPerDay.Should().OnlyContain(row => row.count == 2);
    }

    [Fact(DisplayName =
        "Every batch is allowed expensive YouTube queries at least once every 4 days, and only in an hour that resolves YouTube.")]
    public void every_batch_gets_expensive_youtube_within_four_days_only_when_resolving_youtube()
    {
        // Arrange
        var plans = AllPlans();

        // Act
        var expensiveYouTube = plans.Where(row => row.Plan.ExpensiveYouTube).ToArray();
        var batchesWithExpensive = expensiveYouTube.Select(row => row.Plan.Pass).Distinct().OrderBy(x => x).ToArray();
        var daysBetweenTurns = Enumerable.Range(1, IndexPasses)
            .Select(batch =>
            {
                var days = expensiveYouTube
                    .Where(row => row.Plan.Pass == batch)
                    .Select(row => row.Utc.Date)
                    .Distinct()
                    .OrderBy(d => d)
                    .ToArray();
                return days.Length < 2
                    ? Array.Empty<int>()
                    : days.Zip(days.Skip(1), (a, b) => (b - a).Days).ToArray();
            })
            .ToArray();

        // Assert
        batchesWithExpensive.Should().Equal(1, 2, 3, 4);
        expensiveYouTube.Should().OnlyContain(row => row.Plan.ResolveYouTube);
        daysBetweenTurns.Should().OnlyContain(gaps => gaps.All(gap => gap == 4));
    }

    [Theory(DisplayName =
        "The expensive YouTube rotation is continuous across every year end, leap years included: each day " +
        "gives the turn to the next batch in order, so no batch is repeated or skipped at new year.")]
    [InlineData(2027)]
    [InlineData(2028)]
    [InlineData(2029)]
    [InlineData(2101)]
    public void expensive_youtube_rotation_is_continuous_across_year_ends(int newYear)
    {
        // Arrange: a week either side of 1 January. 2029 follows a leap year, 2101 a skipped leap year.
        var firstDay = new DateTime(newYear, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddDays(-7);
        var days = Enumerable.Range(0, 14).Select(offset => firstDay.AddDays(offset)).ToArray();

        // Act
        var turns = days
            .Select(day => Enumerable.Range(0, HoursPerDay)
                .SelectMany(hour => HourlyIndexingSchedule.For(day.AddHours(hour)))
                .Where(plan => plan.ExpensiveYouTube)
                .Select(plan => plan.Pass)
                .ToArray())
            .ToArray();

        // Assert
        turns.Should().OnlyContain(dayTurns => dayTurns.Length == 1);
        var batches = turns.Select(dayTurns => dayTurns[0]).ToArray();
        batches.Skip(1).Should().Equal(batches.SkipLast(1).Select(batch => batch % IndexPasses + 1));
    }

    [Fact(DisplayName =
        "At most one pass per hour is allowed expensive Spotify queries, and at most one pass per day is allowed expensive YouTube queries.")]
    public void at_most_one_expensive_spotify_per_hour_and_one_expensive_youtube_per_day()
    {
        // Arrange
        var plans = AllPlans();

        // Act
        var spotifyPerHour = plans
            .GroupBy(row => row.Utc)
            .Select(g => g.Count(row => row.Plan.ExpensiveSpotify))
            .ToArray();
        var youtubePerDay = plans
            .GroupBy(row => row.Utc.Date)
            .Select(g => g.Count(row => row.Plan.ExpensiveYouTube))
            .ToArray();

        // Assert
        spotifyPerHour.Should().OnlyContain(count => count <= 1);
        youtubePerDay.Should().OnlyContain(count => count == 1);
    }

    [Fact(DisplayName =
        "The pass pairing is unchanged: even hours run passes 1 and 2, odd hours run passes 3 and 4.")]
    public void pass_pairing_is_unchanged()
    {
        // Arrange
        var plans = AllPlans();

        // Act
        var evenHourPasses = plans.Where(row => row.Utc.Hour % 2 == 0).Select(row => row.Plan.Pass).ToArray();
        var oddHourPasses = plans.Where(row => row.Utc.Hour % 2 == 1).Select(row => row.Plan.Pass).ToArray();
        var passesPerHour = plans.GroupBy(row => row.Utc).Select(g => g.Count()).ToArray();

        // Assert
        evenHourPasses.Should().OnlyContain(pass => pass == 1 || pass == 2);
        oddHourPasses.Should().OnlyContain(pass => pass == 3 || pass == 4);
        passesPerHour.Should().OnlyContain(count => count == 2);
    }

    [Fact(DisplayName =
        "The Indexer activity builds its indexing context from the hour's schedule for its pass.")]
    public async Task indexer_builds_indexing_context_from_schedule_for_pass()
    {
        // Arrange — hour 6: pass 2 is the expensive-Spotify pass; pass 1 is not.
        var scheduleUtc = ScheduleOriginUtc.AddHours(6);
        var operationIds = new[]
        {
            _fixture.Create<Guid>(), _fixture.Create<Guid>(), _fixture.Create<Guid>(), _fixture.Create<Guid>()
        };
        var indexIds = new[]
        {
            new[] { _fixture.Create<Guid>() },
            new[] { _fixture.Create<Guid>() },
            new[] { _fixture.Create<Guid>() },
            new[] { _fixture.Create<Guid>() }
        };
        var baseContext = new IndexerContext(operationIds, indexIds);

        IndexingContext? pass1Context = null;
        IndexingContext? pass2Context = null;

        async Task<IndexerContext> RunPass(int pass)
        {
            var mocker = new AutoMocker();
            mocker.Use(Options.Create(new IndexerOptions { ReleasedDaysAgo = 1 }));
            mocker.Use<IIndexingStrategy>(new IndexingStrategy());
            var reason = "enabled";
            mocker.GetMock<IActivityOptionsProvider>().Setup(x => x.RunIndex(out reason)).Returns(true);
            mocker.GetMock<IActivityMarshaller>()
                .Setup(x => x.Initiate(It.IsAny<Guid>(), It.IsAny<string>()))
                .ReturnsAsync(ActivityStatus.Initiated);
            mocker.GetMock<IActivityMarshaller>()
                .Setup(x => x.Complete(It.IsAny<Guid>(), It.IsAny<string>()))
                .ReturnsAsync(ActivityStatus.Completed);
            mocker.GetMock<IMemoryProbeOrchestrator>()
                .Setup(x => x.Start(It.IsAny<string>()))
                .Returns(mocker.GetMock<IMemoryProbeScope>().Object);
            mocker.GetMock<FunctionContext>()
                .SetupGet(x => x.InvocationId)
                .Returns(_fixture.Create<string>());
            mocker.GetMock<IPodcastsUpdater>()
                .Setup(x => x.UpdatePodcasts(It.IsAny<Guid[]>(), It.IsAny<IndexingContext>()))
                .Callback<Guid[], IndexingContext>((_, context) =>
                {
                    if (pass == 1)
                    {
                        pass1Context = context;
                    }
                    else
                    {
                        pass2Context = context;
                    }
                })
                .ReturnsAsync(true);
            mocker.GetMock<ICatalogueParentsUpdater>()
                .Setup(x => x.UpdateParents(It.IsAny<Guid[]>(), It.IsAny<IndexingContext>()))
                .ReturnsAsync(true);

            var wrapper = new IndexerContextWrapper(baseContext, pass, scheduleUtc);
            return await mocker.CreateInstance<Indexer.Activities.Indexer>()
                .Run(wrapper, mocker.GetMock<FunctionContext>().Object);
        }

        // Act
        await RunPass(1);
        await RunPass(2);

        // Assert
        pass1Context.Should().NotBeNull();
        pass2Context.Should().NotBeNull();
        pass1Context!.SkipExpensiveSpotifyQueries.Should().BeTrue();
        pass2Context!.SkipExpensiveSpotifyQueries.Should().BeFalse();
        pass1Context.IndexSpotify.Should().BeTrue();
        pass2Context.IndexSpotify.Should().BeTrue();
    }

    [Fact(DisplayName =
        "When the Indexer activity runs after the UTC hour rolls, it keeps the orchestration hour's pass plan " +
        "and does not throw, because ScheduleUtc is frozen on the wrapper.")]
    public async Task indexer_keeps_orchestration_schedule_after_hour_rolls()
    {
        // Arrange — odd hour 5 schedules pass 4; wall clock at hour 6 would otherwise throw.
        var scheduleUtc = ScheduleOriginUtc.AddHours(5);
        var expectedPlan = HourlyIndexingSchedule.ForPass(scheduleUtc, 4)!;
        var operationIds = new[]
        {
            _fixture.Create<Guid>(), _fixture.Create<Guid>(), _fixture.Create<Guid>(), _fixture.Create<Guid>()
        };
        var indexIds = new[]
        {
            new[] { _fixture.Create<Guid>() },
            new[] { _fixture.Create<Guid>() },
            new[] { _fixture.Create<Guid>() },
            new[] { _fixture.Create<Guid>() }
        };
        var baseContext = new IndexerContext(operationIds, indexIds);

        IndexingContext? captured = null;
        var mocker = new AutoMocker();
        mocker.Use(Options.Create(new IndexerOptions { ReleasedDaysAgo = 1 }));
        mocker.Use<IIndexingStrategy>(new IndexingStrategy());
        var reason = "enabled";
        mocker.GetMock<IActivityOptionsProvider>().Setup(x => x.RunIndex(out reason)).Returns(true);
        mocker.GetMock<IActivityMarshaller>()
            .Setup(x => x.Initiate(It.IsAny<Guid>(), It.IsAny<string>()))
            .ReturnsAsync(ActivityStatus.Initiated);
        mocker.GetMock<IActivityMarshaller>()
            .Setup(x => x.Complete(It.IsAny<Guid>(), It.IsAny<string>()))
            .ReturnsAsync(ActivityStatus.Completed);
        mocker.GetMock<IMemoryProbeOrchestrator>()
            .Setup(x => x.Start(It.IsAny<string>()))
            .Returns(mocker.GetMock<IMemoryProbeScope>().Object);
        mocker.GetMock<FunctionContext>()
            .SetupGet(x => x.InvocationId)
            .Returns(_fixture.Create<string>());
        mocker.GetMock<IPodcastsUpdater>()
            .Setup(x => x.UpdatePodcasts(It.IsAny<Guid[]>(), It.IsAny<IndexingContext>()))
            .Callback<Guid[], IndexingContext>((_, context) => captured = context)
            .ReturnsAsync(true);
        mocker.GetMock<ICatalogueParentsUpdater>()
            .Setup(x => x.UpdateParents(It.IsAny<Guid[]>(), It.IsAny<IndexingContext>()))
            .ReturnsAsync(true);

        var wrapper = new IndexerContextWrapper(baseContext, 4, scheduleUtc);
        var sut = mocker.CreateInstance<Indexer.Activities.Indexer>();

        // Act
        var result = await sut.Run(wrapper, mocker.GetMock<FunctionContext>().Object);

        // Assert
        result.Success.Should().BeTrue();
        captured.Should().NotBeNull();
        captured!.IndexSpotify.Should().Be(expectedPlan.IndexSpotify);
        captured.SkipYouTubeUrlResolving.Should().Be(!expectedPlan.ResolveYouTube);
        captured.SkipExpensiveSpotifyQueries.Should().Be(!expectedPlan.ExpensiveSpotify);
        captured.SkipExpensiveYouTubeQueries.Should().Be(!expectedPlan.ExpensiveYouTube);
        // Sanity: wall-clock hour 6 has no pass 4 — proving the freeze matters.
        HourlyIndexingSchedule.ForPass(scheduleUtc.AddHours(1), 4).Should().BeNull();
    }
}
