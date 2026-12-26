using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;

namespace RedditPodcastPoster.Persistence.Diagnostics;

/// <summary>
/// Read-only measurement of playable saves per task (#1937 slice 0): how many, how many changed nothing, and their
/// RU. It never changes or skips a write, and adds no read. Saves outside a pass are not counted.
/// </summary>
public static class PlayableWriteProbe
{
    private static readonly AsyncLocal<Pass?> Current = new();

    /// <summary>Counts the saves made until the returned pass is disposed, then logs one line if there were any.</summary>
    public static IDisposable Begin(string task, ILogger logger)
    {
        var pass = new Pass(task, logger, Current.Value);
        Current.Value = pass;
        return pass;
    }

    /// <param name="requestCharge">RU of the write.</param>
    /// <param name="stored">The item as read just before the write, when the save already reads it.</param>
    /// <param name="written">The item written.</param>
    internal static void Record<T>(double requestCharge, T? stored, T written) where T : class
    {
        if (Current.Value is { } pass)
        {
            pass.Add(requestCharge, stored is not null && Unchanged(stored, written), false);
        }
    }

    /// <summary>A write made without reading the stored item first, so it cannot be told whether it changed it.</summary>
    internal static void RecordUncompared(double requestCharge) => Current.Value?.Add(requestCharge, false, true);

    private static bool Unchanged<T>(T stored, T written) => JsonNode.DeepEquals(Comparable(stored), Comparable(written));

    private static JsonNode? Comparable<T>(T item)
    {
        var node = JsonSerializer.SerializeToNode(item);
        if (node is JsonObject document)
        {
            document.Remove("_ts");
            document.Remove("_etag");
        }

        return node;
    }

    private sealed class Pass(string task, ILogger logger, Pass? outer) : IDisposable
    {
        private readonly Lock _gate = new();
        private int _noop;
        private double _requestCharge;
        private int _saves;
        private int _uncompared;

        public void Add(double requestCharge, bool noop, bool uncompared)
        {
            lock (_gate)
            {
                _saves++;
                _requestCharge += requestCharge;
                _noop += noop ? 1 : 0;
                _uncompared += uncompared ? 1 : 0;
            }
        }

        public void Dispose()
        {
            Current.Value = outer;
            if (_saves > 0)
            {
                logger.LogWarning(
                    "PlayableWriteProbe task='{Task}' saves='{Saves}' noop='{Noop}' uncompared='{Uncompared}' ru='{Ru}'.",
                    task, _saves, _noop, _uncompared, _requestCharge.ToString("0.##", CultureInfo.InvariantCulture));
            }
        }
    }
}
