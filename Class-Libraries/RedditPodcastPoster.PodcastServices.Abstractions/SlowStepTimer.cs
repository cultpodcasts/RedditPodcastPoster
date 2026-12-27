using System.Diagnostics;
using Microsoft.Extensions.Logging;

namespace RedditPodcastPoster.PodcastServices.Abstractions;

/// <summary>
/// Attributes time on the submit path (#1865). Wraps one awaited step and, only when it takes at least the threshold,
/// logs a Warning (cost-probe convention: Warning or above only when slow, so function apps that cap at Warning keep it):
/// <c>Submit step slow: step='…' elapsed-ms=… threshold-ms=…</c>. The prefix is stable (App Insights keys off it).
/// A step that throws is logged the same way and its exception propagates unchanged.
/// </summary>
public static class SlowStepTimer
{
    public const string LogMessagePrefix = "Submit step slow:";

    /// <summary>Default threshold for a step to be reported (2 s).</summary>
    public static readonly TimeSpan DefaultThreshold = TimeSpan.FromSeconds(2);

    public static async Task<T> Run<T>(
        ILogger logger,
        string step,
        Func<Task<T>> action,
        TimeSpan? threshold = null)
    {
        var started = Stopwatch.GetTimestamp();
        try
        {
            return await action();
        }
        finally
        {
            Report(logger, step, started, threshold ?? DefaultThreshold);
        }
    }

    public static Task Run(ILogger logger, string step, Func<Task> action, TimeSpan? threshold = null) =>
        Run<bool>(logger, step, async () =>
        {
            await action();
            return true;
        }, threshold);

    private static void Report(ILogger logger, string step, long started, TimeSpan threshold)
    {
        var elapsed = Stopwatch.GetElapsedTime(started);
        if (elapsed >= threshold)
        {
            logger.LogWarning(
                LogMessagePrefix + " step='{Step}' elapsed-ms={ElapsedMs} threshold-ms={ThresholdMs}.",
                step, (long)elapsed.TotalMilliseconds, (long)threshold.TotalMilliseconds);
        }
    }
}
