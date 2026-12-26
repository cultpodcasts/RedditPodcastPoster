using System.Globalization;
using Microsoft.Extensions.Logging;

namespace RedditPodcastPoster.Persistence.Diagnostics;

/// <summary>
/// Measurement of playable saves per task (#1937 slice 0): how many were asked for, how many were skipped because
/// nothing changed, and the RU of the writes made. Saves outside a pass are not counted.
/// </summary>
public static class PlayableWriteProbe
{
    private const int MostWrittenNamed = 5;
    private static readonly AsyncLocal<Pass?> Current = new();

    /// <summary>Counts the saves made until the returned pass is disposed, then logs one line if there were any.</summary>
    public static IDisposable Begin(string task, ILogger logger)
    {
        var pass = new Pass(task, logger, Current.Value);
        Current.Value = pass;
        return pass;
    }

    /// <param name="id">The item written.</param>
    /// <param name="requestCharge">RU of the write.</param>
    internal static void Record(Guid id, double requestCharge) => Current.Value?.Add(id, requestCharge, false);

    /// <summary>A save that changed nothing, so nothing was written.</summary>
    internal static void RecordSkipped(Guid id) => Current.Value?.Add(id, 0, true);

    private sealed class Pass(string task, ILogger logger, Pass? outer) : IDisposable
    {
        private readonly Lock _gate = new();
        private readonly Dictionary<Guid, int> _writes = [];
        private int _noop;
        private double _requestCharge;
        private int _saves;

        public void Add(Guid id, double requestCharge, bool noop)
        {
            lock (_gate)
            {
                _saves++;
                if (!noop)
                {
                    _writes[id] = _writes.GetValueOrDefault(id) + 1;
                }

                _requestCharge += requestCharge;
                _noop += noop ? 1 : 0;
            }
        }

        public void Dispose()
        {
            Current.Value = outer;
            if (_saves > 0)
            {
                var mostWritten = _writes
                    .OrderByDescending(x => x.Value)
                    .ThenBy(x => x.Key)
                    .Take(MostWrittenNamed)
                    .Select(x => $"{x.Key}x{x.Value}");
                logger.LogWarning(
                    "PlayableWriteProbe task='{Task}' saves='{Saves}' noop='{Noop}' ru='{Ru}' most-written='{MostWritten}'.",
                    task, _saves, _noop, _requestCharge.ToString("0.##", CultureInfo.InvariantCulture),
                    string.Join(",", mostWritten));
            }
        }
    }
}
