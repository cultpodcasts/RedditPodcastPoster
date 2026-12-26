using System.Diagnostics;
using RemovedContentReport.Detection;

namespace RemovedContentReport.Availability;

/// <summary>
/// Read-only check of the video ids in a catalogue export (#2145, slice of #1887). It opens no database and
/// changes nothing: the only file it writes is its own list of answers.
/// </summary>
public class AvailabilityAuditProcessor(
    IYouTubeOEmbedClient oEmbedClient,
    IAvailabilityResultsStore resultsStore,
    Lazy<IYouTubeVideoStatusReader> videoStatusReader,
    Func<TimeSpan, CancellationToken, Task> delay)
{
    public const int ExitOk = 0;
    public const int ExitNothingToCheck = 2;
    public const int ExitStoppedByYouTube = 3;
    public const int MinimumDelayMilliseconds = 1200;

    private enum Verdict
    {
        Available,
        Dead,
        NeedsALook,
        Other,
        NotChecked
    }

    public async Task<int> Run(
        RemovedContentReportRequest request,
        TextWriter output,
        CancellationToken cancellationToken = default)
    {
        var items = request.AvailabilityAudit
            .SelectMany(x => CatalogueVideoExport.Read(File.ReadAllText(x)))
            .ToArray();
        return await Run(items, request, output, cancellationToken);
    }

    public async Task<int> Run(
        IReadOnlyList<CatalogueVideoItem> items,
        RemovedContentReportRequest request,
        TextWriter output,
        CancellationToken cancellationToken = default)
    {
        if (items.Count == 0)
        {
            await output.WriteLineAsync("No row with a youtube_id was found in the export.");
            return ExitNothingToCheck;
        }

        var clock = Stopwatch.StartNew();
        // Films, TV and news first; then podcast episodes, newest first.
        var ordered = items
            .OrderBy(x => x.Kind == "Episode")
            .ThenByDescending(x => x.Release, StringComparer.Ordinal)
            .ToArray();
        var videoIds = ordered
            .SelectMany(x => x.AlternateYouTubeIds.Prepend(x.PrimaryYouTubeId))
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        var results = new Dictionary<string, OEmbedOutcome>(
            resultsStore.Load(request.Results), StringComparer.Ordinal);
        var pause = TimeSpan.FromMilliseconds(Math.Max(request.DelayMilliseconds, MinimumDelayMilliseconds));
        var calls = 0;
        var others = new Dictionary<string, string>(StringComparer.Ordinal);
        int? stoppedBy = null;

        foreach (var videoId in videoIds.Where(x => !results.ContainsKey(x)))
        {
            if (calls >= request.MaxChecks)
            {
                break;
            }

            if (calls > 0)
            {
                await delay(pause, cancellationToken);
            }

            var status = await oEmbedClient.GetStatusAsync(videoId, cancellationToken);
            calls++;
            if (status == 429 || status >= 500)
            {
                stoppedBy = status;
                break;
            }

            OEmbedOutcome? outcome = status switch
            {
                200 => OEmbedOutcome.Available,
                404 => OEmbedOutcome.Unavailable,
                401 or 403 => OEmbedOutcome.Refused,
                _ => null
            };
            if (outcome is null)
            {
                others[videoId] = status?.ToString() ?? "no answer";
                continue;
            }

            results[videoId] = outcome.Value;
            resultsStore.Append(request.Results, videoId, outcome.Value);
        }

        var second = await SecondCheck(videoIds, results, request, cancellationToken);
        var verdicts = videoIds.ToDictionary(
            x => x,
            x => others.ContainsKey(x) ? Verdict.Other : Judge(x, results, second.ByVideoId),
            StringComparer.Ordinal);

        await output.WriteLineAsync("# YouTube availability (read-only)");
        await output.WriteLineAsync();
        await output.WriteLineAsync(
            $"Items {items.Count}; distinct videos {videoIds.Length}; answered {videoIds.Count(results.ContainsKey)}; " +
            $"not checked {videoIds.Count(x => verdicts[x] == Verdict.NotChecked)}.");
        await output.WriteLineAsync(
            $"This run: oEmbed calls {calls}; videos.list units {second.QuotaUnits}; " +
            $"seconds {(int)clock.Elapsed.TotalSeconds}.");
        if (others.Count > 0)
        {
            var counted = others.Values.GroupBy(x => x).Select(x => $"{x.Key} x{x.Count()}");
            await output.WriteLineAsync($"Other answers: {string.Join(", ", counted)}.");
        }

        if (stoppedBy is { } code)
        {
            await output.WriteLineAsync($"Stopped early: YouTube answered {code}. Run again later to resume.");
        }

        await output.WriteLineAsync();
        await output.WriteLineAsync(
            "| Kind | Items | Primary available | Primary dead | Needs a look | Other | Not checked |");
        await output.WriteLineAsync("|---|---|---|---|---|---|---|");
        foreach (var kind in ordered.GroupBy(x => x.Kind))
        {
            int Count(Verdict verdict) => kind.Count(x => verdicts[x.PrimaryYouTubeId] == verdict);
            await output.WriteLineAsync(
                $"| {kind.Key} | {kind.Count()} | {Count(Verdict.Available)} | {Count(Verdict.Dead)} | " +
                $"{Count(Verdict.NeedsALook)} | {Count(Verdict.Other)} | {Count(Verdict.NotChecked)} |");
        }

        await output.WriteLineAsync();
        await output.WriteLineAsync("| Kind | Item id | Title | Primary | Verdict | Live alternate | Release | Next |");
        await output.WriteLineAsync("|---|---|---|---|---|---|---|---|");
        foreach (var item in ordered)
        {
            var verdict = verdicts[item.PrimaryYouTubeId];
            if (verdict is Verdict.Available or Verdict.NotChecked)
            {
                continue;
            }

            var (alternate, next) = Alternate(item, verdicts);
            if (verdict != Verdict.Dead)
            {
                next = verdict == Verdict.NeedsALook ? "look before doing anything" : "run again";
            }

            await output.WriteLineAsync(
                $"| {item.Kind} | {item.Id} | {Cell(item.Title)} | {item.PrimaryYouTubeId} | " +
                $"{Name(verdict)} | {alternate} | {item.Release} | {next} |");
        }

        return stoppedBy is null ? ExitOk : ExitStoppedByYouTube;
    }

    /// <summary>
    /// What the item's alternates allow to be done about a dead primary. Removal is only advised when every one of
    /// them is dead (or there are none): an alternate not known to be dead may still play.
    /// </summary>
    private static (string Alternate, string Next) Alternate(
        CatalogueVideoItem item,
        IReadOnlyDictionary<string, Verdict> verdicts)
    {
        var live = item.AlternateYouTubeIds.FirstOrDefault(x => verdicts[x] == Verdict.Available);
        if (live is not null)
        {
            return (live, "curator: promote the live alternate");
        }

        var open = item.AlternateYouTubeIds
            .Where(x => verdicts[x] != Verdict.Dead)
            .OrderBy(x => verdicts[x])
            .FirstOrDefault();
        if (open is null)
        {
            return ("none", "curator: replace or remove");
        }

        return ($"{Name(verdicts[open])}: {open}",
            verdicts[open] == Verdict.NeedsALook
                ? "check the alternate first"
                : "check the alternate first (run again)");
    }

    private static string Name(Verdict verdict) => verdict switch
    {
        Verdict.Dead => "dead",
        Verdict.NeedsALook => "needs a look",
        Verdict.NotChecked => "unchecked",
        Verdict.Other => "other",
        _ => "available"
    };

    private async Task<YouTubeStatusReadResult> SecondCheck(
        IReadOnlyList<string> videoIds,
        IReadOnlyDictionary<string, OEmbedOutcome> results,
        RemovedContentReportRequest request,
        CancellationToken cancellationToken)
    {
        var refused = videoIds
            .Where(x => results.TryGetValue(x, out var outcome) && outcome == OEmbedOutcome.Refused)
            .ToArray();
        if (!request.SecondCheck || refused.Length == 0)
        {
            return new YouTubeStatusReadResult(
                new Dictionary<string, YouTubeUploadSignal>(), 0, 0, false, false);
        }

        return await videoStatusReader.Value.ReadAsync(refused, request.MaxQuotaUnits, cancellationToken);
    }

    private static Verdict Judge(
        string videoId,
        IReadOnlyDictionary<string, OEmbedOutcome> results,
        IReadOnlyDictionary<string, YouTubeUploadSignal> second)
    {
        if (!results.TryGetValue(videoId, out var outcome))
        {
            return Verdict.NotChecked;
        }

        if (outcome != OEmbedOutcome.Refused)
        {
            return outcome == OEmbedOutcome.Available ? Verdict.Available : Verdict.Dead;
        }

        return second.TryGetValue(videoId, out var signal)
            ? signal.State switch
            {
                // Public or unlisted: it plays on YouTube and is only not shown elsewhere.
                YouTubeUploadState.Available => Verdict.Available,
                YouTubeUploadState.Error or YouTubeUploadState.NotChecked => Verdict.NeedsALook,
                _ => Verdict.Dead
            }
            : Verdict.NeedsALook;
    }

    private static string Cell(string text) =>
        text.Replace("|", "/", StringComparison.Ordinal).ReplaceLineEndings(" ");
}
