using System.Text.Json;
using Api.Configuration;
using Api.Models;
using Api.Services.Discovery;
using AutoFixture;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Moq;
using Moq.AutoMock;
using RedditPodcastPoster.Models.Discovery;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using RedditPodcastPoster.PushSubscriptions.Builders;
using RedditPodcastPoster.PushSubscriptions.Models;
using RedditPodcastPoster.PushSubscriptions.Publishers;
using Xunit;

namespace FunctionHost.Tests.BusinessRules.DiscoveryReviewNotifications;

public class DiscoveryReviewNotificationRules
{
    private readonly Fixture _fixture = new();
    private readonly AutoMocker _mocker = new();
    private readonly List<DiscoveryReviewNotification> _sent = [];
    private IReadOnlyList<DiscoveryResultsDocument> _documents = [];
    private bool _refuseTransition;
    private bool _pushThrows;

    public DiscoveryReviewNotificationRules()
    {
        _mocker.Use(TimeProvider.System);
        _mocker.GetMock<IDiscoveryResultsService>()
            .Setup(s => s.GetDocuments(It.IsAny<IEnumerable<Guid>>()))
            .ReturnsAsync(() => _documents);
        _mocker.GetMock<IDiscoveryResultsRepository>()
            .Setup(r => r.TryTransitionState(It.IsAny<Guid>(), It.IsAny<DiscoveryResultsDocumentState>(),
                It.IsAny<DiscoveryResultsDocumentState>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => !_refuseTransition);
        _mocker.GetMock<IDiscoverySubmissionsRepository>()
            .Setup(r => r.Save(It.IsAny<DiscoverySubmission>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        _mocker.GetMock<INotificationPublisher>()
            .Setup(p => p.SendDiscoveryReviewNotification(It.IsAny<DiscoveryReviewNotification>()))
            .Returns((DiscoveryReviewNotification n) =>
            {
                _sent.Add(n);
                return _pushThrows ? Task.FromException(new InvalidOperationException("push down")) : Task.CompletedTask;
            });
        Configure(true);
    }

    private void Configure(bool enabled) =>
        _mocker.Use(Options.Create(new DiscoveryReviewNotificationsOptions { Enabled = enabled }));

    private DiscoveryResultsDocument Report(int results) =>
        new(DateTime.UtcNow.AddDays(-1),
            Enumerable.Range(0, results).Select(_ => new DiscoveryResult { Id = _fixture.Create<Guid>() }).ToList())
        {
            SearchSince = _fixture.Create<string>()
        };

    private Task<DiscoverySubmissionHoldResult> Hold(params DiscoveryResultsDocument[] reports)
    {
        _documents = reports;
        var accepted = reports.SelectMany(r => r.DiscoveryResults).Select(r => r.Id).ToArray();
        var sut = _mocker.CreateInstance<DiscoverySubmissionHoldService>();
        return sut.HoldAsync(
            new DiscoverySubmitRequest
            {
                DiscoveryResultsDocumentIds = reports.Select(r => r.Id).ToArray(),
                ResultIds = accepted
            },
            _fixture.Create<string>(), [], CancellationToken.None);
    }

    [Fact(DisplayName =
        "With discoveryReviewNotifications disabled (the default) a held submission sends no push, because nothing is notified until the feature is switched on.")]
    public async Task disabled_sends_nothing()
    {
        // Arrange
        Configure(false);

        // Act
        var result = await Hold(Report(2));

        // Assert
        result.Status.Should().Be(DiscoverySubmissionHoldStatus.Held);
        _sent.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "When enabled, a held submission sends exactly one push naming the submission, its report count and its picked-result count, because supervisors need to know a review is waiting.")]
    public async Task enabled_sends_one_push_per_new_submission()
    {
        // Arrange
        var report = Report(3);

        // Act
        var result = await Hold(report);

        // Assert
        result.Status.Should().Be(DiscoverySubmissionHoldStatus.Held);
        var sent = _sent.Should().ContainSingle().Subject;
        sent.SubmissionId.Should().Be(result.SubmissionId!.Value);
        sent.NumberOfReports.Should().Be(1);
        sent.NumberOfResults.Should().Be(3);
    }

    [Fact(DisplayName =
        "A submission covering several reports sends one push, not one per report, because the review is one queue row.")]
    public async Task several_reports_send_one_push()
    {
        // Arrange
        var reports = new[] { Report(2), Report(1), Report(4) };

        // Act
        var result = await Hold(reports);

        // Assert
        result.Status.Should().Be(DiscoverySubmissionHoldStatus.Held);
        var sent = _sent.Should().ContainSingle().Subject;
        sent.NumberOfReports.Should().Be(3);
        sent.NumberOfResults.Should().Be(7);
    }

    [Fact(DisplayName =
        "A push failure after the submission is saved does not fail the submit and does not delete the submission or release the reports, because the review is already held.")]
    public async Task push_failure_does_not_fail_the_submit()
    {
        // Arrange
        _pushThrows = true;

        // Act
        var result = await Hold(Report(2));

        // Assert
        result.Status.Should().Be(DiscoverySubmissionHoldStatus.Held);
        _sent.Should().ContainSingle();
        _mocker.GetMock<IDiscoverySubmissionsRepository>()
            .Verify(r => r.Delete(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
        _mocker.GetMock<IDiscoveryResultsRepository>().Verify(r => r.TryTransitionState(It.IsAny<Guid>(),
            DiscoveryResultsDocumentState.PendingSupervisor, DiscoveryResultsDocumentState.Unprocessed,
            It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact(DisplayName =
        "A retried submit whose reports are already held (409 Conflict) sends no push, because no new submission was saved.")]
    public async Task retried_conflict_sends_nothing()
    {
        var report = Report(2);
        // Arrange
        report.State = DiscoveryResultsDocumentState.PendingSupervisor;

        // Act
        var result = await Hold(report);

        // Assert
        result.Status.Should().Be(DiscoverySubmissionHoldStatus.Conflict);
        _sent.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "A submit that loses the report-transition race (Conflict) sends no push, because nothing was saved.")]
    public async Task transition_race_sends_nothing()
    {
        // Arrange
        _refuseTransition = true;

        // Act
        var result = await Hold(Report(2));

        // Assert
        result.Status.Should().Be(DiscoverySubmissionHoldStatus.Conflict);
        _sent.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "A failed hold (the save throws and the cleanup path runs) sends no push, because no review is waiting.")]
    public async Task failed_hold_sends_nothing()
    {
        // Arrange
        _mocker.GetMock<IDiscoverySubmissionsRepository>()
            .Setup(r => r.Save(It.IsAny<DiscoverySubmission>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException());

        // Act
        var result = await Hold(Report(1));

        // Assert
        result.Status.Should().Be(DiscoverySubmissionHoldStatus.Failed);
        _sent.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "The new-review push payload links to /discovery-review, is tagged discovery-review and reports the picked and report counts, because tapping it must open the review queue.")]
    public void payload_links_to_discovery_review()
    {
        // Arrange
        var at = new DateTimeOffset(2026, 12, 13, 9, 0, 0, TimeSpan.Zero);

        // Act
        var payload = DiscoveryReviewPayloadBuilder.Build(new DiscoveryReviewNotification(Guid.NewGuid(), 1, 10), at);

        // Assert
        var json = JsonSerializer.Serialize(payload);
        var notification = payload.Notification!;
        notification.Title.Should().Be("New AI discovery review");
        notification.Body.Should().Be("10 picked from 1 report awaiting review.");
        notification.Tag.Should().Be("discovery-review");
        notification.Timestamp.Should().Be(at.ToUnixTimeMilliseconds());
        notification.Data!.OnActionClick!["default"].Url!.ToString().Should().Be("/discovery-review");
        notification.Data.OnActionClick["review"].Url!.ToString().Should().Be("/discovery-review");
        json.Should().Contain("/discovery-review").And.NotContain("\"/discovery\"");
    }

    [Fact(DisplayName =
        "Default options leave discoveryReviewNotifications off and valid with no configuration present, because no host may fail at startup.")]
    public void default_options_are_off_and_do_not_break_startup()
    {
        // Arrange
        var configuration = new ConfigurationBuilder().Build();
        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(configuration);
        services.AddOptions<DiscoveryReviewNotificationsOptions>()
            .BindConfiguration(DiscoveryReviewNotificationsOptions.SectionName)
            .ValidateOnStart();

        // Act
        using var provider = services.BuildServiceProvider();
        var options = provider.GetRequiredService<IOptions<DiscoveryReviewNotificationsOptions>>().Value;

        // Assert
        options.Enabled.Should().BeFalse();
        DiscoveryReviewNotificationsOptions.SectionName.Should().Be("discoveryReviewNotifications");
    }

    [Fact(DisplayName =
        "Setting discoveryReviewNotifications:Enabled to true in configuration switches the feature on.")]
    public void configuration_enables_the_feature()
    {
        // Arrange
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["discoveryReviewNotifications:Enabled"] = "true" })
            .Build();
        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(configuration);
        services.AddOptions<DiscoveryReviewNotificationsOptions>()
            .BindConfiguration(DiscoveryReviewNotificationsOptions.SectionName);

        // Act
        using var provider = services.BuildServiceProvider();

        // Assert
        provider.GetRequiredService<IOptions<DiscoveryReviewNotificationsOptions>>().Value.Enabled.Should().BeTrue();
    }
}
