using FluentAssertions;
using Indexer.Models;
using Indexer.Orchestrations;
using Indexer.Triggers;
using Microsoft.Azure.Functions.Worker;
using Microsoft.DurableTask;
using Microsoft.DurableTask.Client;
using Moq;
using Moq.AutoMock;
using Xunit;

namespace Indexer.Tests.BusinessRules;

public class HourlyTimerOncePerHourRules
{
    private readonly AutoMocker _mocker = new();
    // Target-typed, not from AutoMocker: it cannot build a class whose constructor takes a string.
    private readonly Mock<DurableTaskClient> _client = new("client");
    private readonly List<OrchestrationMetadata> _instances = [];
    private readonly DateTimeOffset _hourStart =
        HourlyOrchestrationCatchUpEvaluator.GetUtcHourStart(DateTime.UtcNow);
    private int _scheduled;

    public HourlyTimerOncePerHourRules()
    {
        _mocker.GetMock<TimeProvider>().Setup(x => x.GetUtcNow()).Returns(() => _hourStart.AddMinutes(9));
        _client
            .Setup(x => x.GetAllInstancesAsync(It.IsAny<OrchestrationQuery?>()))
            .Returns(() => Pageable.Create<OrchestrationMetadata>((_, _) =>
                Task.FromResult(new Page<OrchestrationMetadata>(_instances))));
        _client
            .Setup(x => x.ScheduleNewOrchestrationInstanceAsync(
                It.IsAny<TaskName>(), It.IsAny<object?>(), It.IsAny<StartOrchestrationOptions?>(),
                It.IsAny<CancellationToken>()))
            .Callback(() => _scheduled++)
            .ReturnsAsync(Guid.NewGuid().ToString());
    }

    private void HourlyInstance(TimeSpan intoTheHour, OrchestrationRuntimeStatus status) =>
        _instances.Add(new OrchestrationMetadata(nameof(HourlyOrchestration), Guid.NewGuid().ToString())
        {
            CreatedAt = _hourStart.Add(intoTheHour),
            RuntimeStatus = status
        });

    private Task RunHourly() =>
        _mocker.CreateInstance<OrchestrationTrigger>()
            .RunHourly(new TimerInfo(), _client.Object, CancellationToken.None);

    [Theory(DisplayName =
        "The Hourly timer schedules nothing when its hour already has a running, finished or newly scheduled run, " +
        "such as one the catch-up timer started first, so the hour is not run twice (#2220).")]
    [InlineData(OrchestrationRuntimeStatus.Running)]
    [InlineData(OrchestrationRuntimeStatus.Completed)]
    [InlineData(OrchestrationRuntimeStatus.Failed)]
    [InlineData(OrchestrationRuntimeStatus.Terminated)]
    [InlineData(OrchestrationRuntimeStatus.Pending)]
    public async Task hour_already_covered(OrchestrationRuntimeStatus status)
    {
        // Arrange
        HourlyInstance(TimeSpan.FromMinutes(8), status);

        // Act
        await RunHourly();

        // Assert
        _scheduled.Should().Be(0);
    }

    [Fact(DisplayName = "The Hourly timer schedules a run when only an earlier hour has one (#2220).")]
    public async Task earlier_hour_does_not_count()
    {
        // Arrange
        HourlyInstance(TimeSpan.FromMinutes(-57), OrchestrationRuntimeStatus.Completed);

        // Act
        await RunHourly();

        // Assert
        _scheduled.Should().Be(1);
    }

    [Fact(DisplayName =
        "A run of this hour that never started, and is past the stale limit, does not stop the Hourly timer (#2220).")]
    public async Task stale_pending_run_is_replaced()
    {
        // Arrange
        HourlyInstance(TimeSpan.FromMinutes(1), OrchestrationRuntimeStatus.Pending);

        // Act
        await RunHourly();

        // Assert
        _scheduled.Should().Be(1);
    }
}
