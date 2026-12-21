using FluentAssertions;
using Microsoft.Extensions.Logging;
using RedditPodcastPoster.Episodes.TestSupport;
using RedditPodcastPoster.PodcastServices.Abstractions;

namespace RedditPodcastPoster.UrlSubmission.Tests.BusinessRules.UrlSubmission;

/// <summary>
/// #1865: a submit took ~23 s with ~22 s unlogged. Every awaited step on the submit path is wrapped by
/// <see cref="SlowStepTimer"/>, which logs a Warning with a stable prefix only when the step is slow.
/// </summary>
public class SlowStepTimerRules
{
    [Fact(DisplayName =
        "RULE (#1865): a step at or over the threshold logs one Warning with the stable 'Submit step slow:' prefix, the step name and elapsed-ms, and returns the step's result unchanged.")]
    public async Task Slow_step_logs_warning_and_returns_result()
    {
        // Arrange
        var logger = new RecordingLogger<SlowStepTimerRules>();

        // Act
        var result = await SlowStepTimer.Run(logger, "youtube-resolve", () => Task.FromResult(42), TimeSpan.Zero);

        // Assert
        result.Should().Be(42);
        logger.Entries.Should().ContainSingle(e =>
            e.Level == LogLevel.Warning &&
            e.Message.StartsWith(SlowStepTimer.LogMessagePrefix) &&
            e.Message.Contains("step='youtube-resolve'") &&
            e.Message.Contains("elapsed-ms="));
    }

    [Fact(DisplayName =
        "RULE (#1865): a step under the threshold logs nothing at all (cost-probe convention: Warning only when slow).")]
    public async Task Fast_step_logs_nothing()
    {
        // Arrange
        var logger = new RecordingLogger<SlowStepTimerRules>();

        // Act
        var result = await SlowStepTimer.Run(logger, "episodes-load", () => Task.FromResult("ok"), TimeSpan.FromHours(1));

        // Assert
        result.Should().Be("ok");
        logger.Entries.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "RULE (#1865): a slow step that throws is still attributed (Warning logged) and its exception propagates unchanged.")]
    public async Task Slow_failing_step_is_logged_and_rethrown()
    {
        // Arrange
        var logger = new RecordingLogger<SlowStepTimerRules>();

        // Act
        var act = () => SlowStepTimer.Run<int>(logger, "spotify-resolve",
            () => throw new InvalidOperationException("boom"), TimeSpan.Zero);

        // Assert
        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("boom");
        logger.Entries.Should().ContainSingle(e =>
            e.Level == LogLevel.Warning && e.Message.Contains("step='spotify-resolve'"));
    }
}
