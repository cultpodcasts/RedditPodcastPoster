using System.Reflection;
using AutoFixture;
using Discovery.Services;
using Discovery.Triggers;
using FluentAssertions;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Moq;
using Moq.AutoMock;
using RedditPodcastPoster.Models.Discovery;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using RedditPodcastPoster.PushSubscriptions.Builders;
using RedditPodcastPoster.PushSubscriptions.Configuration;
using RedditPodcastPoster.PushSubscriptions.Extensions;
using RedditPodcastPoster.PushSubscriptions.Models;
using RedditPodcastPoster.PushSubscriptions.Publishers;
using Xunit;

namespace Discovery.Tests.BusinessRules.DiscoveryReviewOverdue;

public class DiscoveryReviewOverdueRules
{
    private readonly Fixture _fixture = new();
    private readonly AutoMocker _mocker = new();
    private readonly FakeTimeProvider _time = new(DateTimeOffset.UtcNow);
    private readonly List<StoredReport> _reports = [];
    private readonly List<DiscoveryReviewOverdueNotification> _sent = [];
    private readonly DiscoveryScheduleConfig _schedule = DiscoveryScheduleConfig.CreateDefault();
    private IReadOnlyList<Guid>? _frozenCandidates;
    private bool _pushThrows;
    private bool _pushNeverCompletes;

    public DiscoveryReviewOverdueRules()
    {
        _mocker.Use<TimeProvider>(_time);
        _mocker.GetMock<IDiscoveryScheduleProvider>()
            .Setup(p => p.GetAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => _schedule);
        _mocker.GetMock<IDiscoveryResultsRepository>()
            .Setup(r => r.GetOverdueUnprocessedIds(It.IsAny<DateTime>(), It.IsAny<DateTime>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync((DateTime before, DateTime after, CancellationToken _) =>
                _frozenCandidates ??= _reports
                    .Where(r => r.State == DiscoveryResultsDocumentState.Unprocessed && r.AlertedAt is null &&
                                r.SavedAt <= before && r.SavedAt >= after)
                    .Select(r => r.Id).ToList());
        _mocker.GetMock<IDiscoveryResultsRepository>()
            .Setup(r => r.TryMarkOverdueAlerted(It.IsAny<Guid>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Guid id, DateTime at, CancellationToken _) =>
            {
                lock (_reports)
                {
                    var report = _reports.Single(r => r.Id == id);
                    if (report.State != DiscoveryResultsDocumentState.Unprocessed || report.AlertedAt is not null)
                    {
                        return false;
                    }

                    report.AlertedAt = at;
                    return true;
                }
            });
        _mocker.GetMock<INotificationPublisher>()
            .Setup(p => p.SendDiscoveryReviewOverdueNotification(It.IsAny<DiscoveryReviewOverdueNotification>()))
            .Returns((DiscoveryReviewOverdueNotification n) =>
            {
                _sent.Add(n);
                if (_pushNeverCompletes)
                {
                    return new TaskCompletionSource().Task;
                }

                return _pushThrows ? Task.FromException(new InvalidOperationException("push down")) : Task.CompletedTask;
            });
        Configure(overdueEnabled: true);
    }

    private void Configure(bool overdueEnabled, bool enabled = true, TimeSpan? pushTimeout = null) =>
        _mocker.Use(Options.Create(new DiscoveryReviewNotificationsOptions
        {
            Enabled = enabled,
            OverdueEnabled = overdueEnabled,
            PushTimeout = pushTimeout ?? DiscoveryReviewNotificationsOptions.DefaultPushTimeout
        }));

    private StoredReport AddReport(TimeSpan age,
        DiscoveryResultsDocumentState state = DiscoveryResultsDocumentState.Unprocessed, DateTime? alertedAt = null)
    {
        var report = new StoredReport(_fixture.Create<Guid>(), state, _time.GetUtcNow().UtcDateTime - age, alertedAt);
        _reports.Add(report);
        return report;
    }

    private Task<int> Sweep() => _mocker.CreateInstance<DiscoveryReviewOverdueSweeper>().Sweep(CancellationToken.None);

    [Fact(DisplayName =
        "A report younger than the overdue threshold (10 minutes) is not alerted, because the AI still has time to review it.")]
    public async Task not_overdue_before_ten_minutes()
    {
        // Arrange
        var report = AddReport(TimeSpan.FromMinutes(9));

        // Act
        var claimed = await Sweep();

        // Assert
        claimed.Should().Be(0);
        _sent.Should().BeEmpty();
        report.AlertedAt.Should().BeNull();
    }

    [Theory(DisplayName =
        "The overdue boundary is exact: a report saved exactly 10 minutes ago is alerted, one second younger is not, because OverdueAfter is the inclusive threshold.")]
    [InlineData(599, false)]
    [InlineData(600, true)]
    public async Task ten_minute_boundary_is_exact(int ageSeconds, bool alerted)
    {
        // Arrange
        AddReport(TimeSpan.FromSeconds(ageSeconds));

        // Act
        var claimed = await Sweep();

        // Assert
        claimed.Should().Be(alerted ? 1 : 0);
        _sent.Count.Should().Be(alerted ? 1 : 0);
    }

    [Theory(DisplayName =
        "The MaxAge boundary is exact: a report saved exactly 12 hours ago is still alerted, one second older is ignored, because MaxAge is the inclusive ceiling.")]
    [InlineData(43200, true)]
    [InlineData(43201, false)]
    public async Task twelve_hour_boundary_is_exact(int ageSeconds, bool alerted)
    {
        // Arrange
        AddReport(TimeSpan.FromSeconds(ageSeconds));

        // Act
        var claimed = await Sweep();

        // Assert
        claimed.Should().Be(alerted ? 1 : 0);
        _sent.Count.Should().Be(alerted ? 1 : 0);
    }

    [Fact(DisplayName =
        "An Unprocessed report older than 10 minutes is alerted once, with a push naming it and the threshold, because no AI review arrived in time.")]
    public async Task overdue_after_ten_minutes_alerts_once()
    {
        // Arrange
        var report = AddReport(TimeSpan.FromMinutes(11));

        // Act
        var claimed = await Sweep();

        // Assert
        claimed.Should().Be(1);
        var sent = _sent.Should().ContainSingle().Subject;
        sent.NumberOfReports.Should().Be(1);
        sent.OverdueAfter.Should().Be(TimeSpan.FromMinutes(10));
        report.AlertedAt.Should().NotBeNull();
        report.AlertedAt!.Value.Kind.Should().Be(DateTimeKind.Utc);
    }

    [Fact(DisplayName =
        "A report is never alerted twice: later sweeps send nothing for a report that already carries overdueAlertedAt, because one alert per stuck report.")]
    public async Task never_alerted_twice()
    {
        // Arrange
        AddReport(TimeSpan.FromMinutes(30));
        await Sweep();
        _sent.Clear();

        // Act
        var claimed = await Sweep();

        // Assert
        claimed.Should().Be(0);
        _sent.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "Two sweeps racing on one report send one alert, because the ETag claim has exactly one winner.")]
    public async Task claim_race_alerts_once()
    {
        // Arrange
        AddReport(TimeSpan.FromMinutes(30));
        _frozenCandidates = _reports.Select(r => r.Id).ToList();

        // Act
        var results = await Task.WhenAll(Sweep(), Sweep());

        // Assert
        results.Sum().Should().Be(1);
        _sent.Should().ContainSingle();
    }

    [Fact(DisplayName =
        "A report older than MaxAge (12 hours) is ignored, because enabling the sweep must not flood with backlog.")]
    public async Task older_than_max_age_is_ignored()
    {
        // Arrange
        var report = AddReport(TimeSpan.FromHours(12) + TimeSpan.FromMinutes(5));

        // Act
        var claimed = await Sweep();

        // Assert
        claimed.Should().Be(0);
        _sent.Should().BeEmpty();
        report.AlertedAt.Should().BeNull();
    }

    [Theory(DisplayName =
        "A report already held for a supervisor or processed is never alerted as overdue, because an AI has already reviewed it.")]
    [InlineData(DiscoveryResultsDocumentState.PendingSupervisor)]
    [InlineData(DiscoveryResultsDocumentState.Processed)]
    public async Task submitted_or_held_reports_are_ignored(DiscoveryResultsDocumentState state)
    {
        // Arrange
        AddReport(TimeSpan.FromMinutes(30), state);

        // Act
        var claimed = await Sweep();

        // Assert
        claimed.Should().Be(0);
        _sent.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "A report that is held between the candidate query and the claim is not alerted, because the claim re-checks it is still Unprocessed.")]
    public async Task report_held_after_query_is_not_alerted()
    {
        // Arrange
        var report = AddReport(TimeSpan.FromMinutes(30));
        _frozenCandidates = [report.Id];
        report.State = DiscoveryResultsDocumentState.PendingSupervisor;

        // Act
        var claimed = await Sweep();

        // Assert
        claimed.Should().Be(0);
        _sent.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "With OverdueEnabled false the sweep sends nothing and claims nothing even when the new-review Enabled switch is true, because the sweep has its own switch.")]
    public async Task overdue_disabled_sends_nothing_even_when_enabled_is_true()
    {
        // Arrange
        Configure(overdueEnabled: false, enabled: true);
        var report = AddReport(TimeSpan.FromMinutes(30));

        // Act
        var claimed = await Sweep();

        // Assert
        claimed.Should().Be(0);
        _sent.Should().BeEmpty();
        report.AlertedAt.Should().BeNull();
        _mocker.GetMock<IDiscoveryResultsRepository>().Verify(
            r => r.GetOverdueUnprocessedIds(It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact(DisplayName =
        "With the discovery schedule disabled the sweep is silent and claims nothing, because no AI review is expected.")]
    public async Task schedule_disabled_is_silent()
    {
        // Arrange
        _schedule.Enabled = false;
        var report = AddReport(TimeSpan.FromMinutes(30));

        // Act
        var claimed = await Sweep();

        // Assert
        claimed.Should().Be(0);
        _sent.Should().BeEmpty();
        report.AlertedAt.Should().BeNull();
    }

    [Fact(DisplayName =
        "Several overdue reports in one sweep send exactly one batched push naming the count, because one push per run avoids spamming admins.")]
    public async Task several_overdue_reports_send_one_push()
    {
        // Arrange
        AddReport(TimeSpan.FromMinutes(11));
        AddReport(TimeSpan.FromMinutes(40));
        AddReport(TimeSpan.FromHours(3));

        // Act
        var claimed = await Sweep();

        // Assert
        claimed.Should().Be(3);
        _sent.Should().ContainSingle().Which.NumberOfReports.Should().Be(3);
        _reports.Should().OnlyContain(r => r.AlertedAt != null);
    }

    [Fact(DisplayName =
        "A failing push does not break the sweep and the report stays claimed (never re-alerted), because the claim is taken before the send.")]
    public async Task push_failure_does_not_break_sweep()
    {
        // Arrange
        _pushThrows = true;
        var report = AddReport(TimeSpan.FromMinutes(30));

        // Act
        var claimed = await Sweep();
        var again = await Sweep();

        // Assert
        claimed.Should().Be(1);
        again.Should().Be(0);
        report.AlertedAt.Should().NotBeNull();
        _sent.Should().ContainSingle();
    }

    [Fact(DisplayName =
        "A push that never completes is abandoned after PushTimeout and the sweep returns, because a slow endpoint must not hold the timer.")]
    public async Task push_timeout_does_not_hang_sweep()
    {
        // Arrange
        Configure(overdueEnabled: true, pushTimeout: TimeSpan.FromMilliseconds(50));
        _pushNeverCompletes = true;
        AddReport(TimeSpan.FromMinutes(30));

        // Act
        var claimed = await Sweep().WaitAsync(TimeSpan.FromSeconds(10));

        // Assert
        claimed.Should().Be(1);
        _sent.Should().ContainSingle();
    }

    [Fact(DisplayName =
        "A failure reading the candidates is swallowed and sends nothing, because the timer must never fail the host.")]
    public async Task repository_failure_does_not_throw()
    {
        // Arrange
        _mocker.GetMock<IDiscoveryResultsRepository>()
            .Setup(r => r.GetOverdueUnprocessedIds(It.IsAny<DateTime>(), It.IsAny<DateTime>(),
                It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("cosmos down"));

        // Act
        var claimed = await Sweep();

        // Assert
        claimed.Should().Be(0);
        _sent.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "The overdue push links to /discovery with tag discovery-review-overdue, because an Unprocessed report is curated there, not in the review queue.")]
    public void payload_links_to_discovery()
    {
        // Arrange
        var overdue = new DiscoveryReviewOverdueNotification(2, TimeSpan.FromMinutes(10));

        // Act
        var payload = DiscoveryReviewOverduePayloadBuilder.Build(overdue, DateTimeOffset.UtcNow);

        // Assert
        var pushed = payload.Notification!;
        pushed.Tag.Should().Be("discovery-review-overdue");
        pushed.Title.Should().Be("Discovery review overdue");
        pushed.Data!.OnActionClick!["default"].Url!.ToString().Should().Be("/discovery");
        pushed.Body.Should().Be("2 discovery reports waiting over 10 minutes with no AI review.");
    }

    [Fact(DisplayName =
        "The overdue timer is pinned to every 5 minutes (0 */5 * * * *), is named DiscoveryReviewOverdue and does not run on startup, because the Azure disable switch and the cost estimate key off them.")]
    public void timer_expression_is_pinned()
    {
        // Arrange
        var run = typeof(DiscoveryReviewOverdueTrigger).GetMethod(nameof(DiscoveryReviewOverdueTrigger.Run))!;

        // Act
        var function = run.GetCustomAttribute<FunctionAttribute>();
        var timer = run.GetParameters()[0].GetCustomAttribute<TimerTriggerAttribute>();

        // Assert
        function!.Name.Should().Be("DiscoveryReviewOverdue");
        timer!.Schedule.Should().Be("0 */5 * * * *");
        timer.RunOnStartup.Should().BeFalse();
    }

    [Fact(DisplayName =
        "Registered through the shared AddDiscoveryReviewNotifications with no configuration present, both switches resolve off with the 10 minute, 12 hour and 5 second defaults, because no host may fail at startup.")]
    public void defaults_are_off_and_valid()
    {
        // Arrange
        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder().Build());
        services.AddDiscoveryReviewNotifications();

        // Act
        var options = services.BuildServiceProvider().GetRequiredService<IOptions<DiscoveryReviewNotificationsOptions>>().Value;

        // Assert
        options.Enabled.Should().BeFalse();
        options.OverdueEnabled.Should().BeFalse();
        options.EffectiveOverdueAfter.Should().Be(TimeSpan.FromMinutes(10));
        options.EffectiveMaxAge.Should().Be(TimeSpan.FromHours(12));
        options.EffectivePushTimeout.Should().Be(TimeSpan.FromSeconds(5));
    }

    [Fact(DisplayName =
        "Section discoveryReviewNotifications binds OverdueEnabled independently of Enabled, because turning on the new-review push must not turn on the sweep.")]
    public void overdue_switch_binds_independently()
    {
        // Arrange
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["discoveryReviewNotifications:Enabled"] = "true"
            }).Build();
        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(configuration);
        services.AddDiscoveryReviewNotifications();

        // Act
        var options = services.BuildServiceProvider().GetRequiredService<IOptions<DiscoveryReviewNotificationsOptions>>().Value;

        // Assert
        options.Enabled.Should().BeTrue();
        options.OverdueEnabled.Should().BeFalse();
    }

    private sealed class StoredReport(Guid id, DiscoveryResultsDocumentState state, DateTime savedAt, DateTime? alertedAt)
    {
        public Guid Id { get; } = id;
        public DiscoveryResultsDocumentState State { get; set; } = state;
        public DateTime SavedAt { get; } = savedAt;
        public DateTime? AlertedAt { get; set; } = alertedAt;
    }
}
