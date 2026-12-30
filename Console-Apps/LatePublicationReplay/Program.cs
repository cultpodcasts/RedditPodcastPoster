using System.Collections.Concurrent;
using System.Text;
using LatePublicationReplay;
using RedditPodcastPoster.Configuration;

if (VersionInfo.TryHandleVersionRequest(args))
{
    return 0;
}

// Read-only replay of proposed late-publication matching rules (#2298). Changes no production matcher.
// Usage: <backup episode directory> <output directory> <http cache directory> [apple show count]
if (args.Length < 3)
{
    Console.Error.WriteLine("usage: <backup-episode-dir> <output-dir> <cache-dir> [apple-shows]");
    return 1;
}

var appleShows = args.Length > 3 ? int.Parse(args[3]) : 120;
var web = new Public(args[2]);
var variants = Rules.Variants;
var report = new StringBuilder();
var detail = new StringBuilder();

var backup = Backup.Load(args[0]);
var shows = backup
    .Where(x => !x.Ep.Removed)
    .GroupBy(x => x.PodcastId)
    .Select(g => g.Select(x => x.Ep).ToList())
    .OrderBy(g => g[0].Show, StringComparer.Ordinal)
    .ToList();
Console.WriteLine($"{backup.Count} records, {shows.Count} shows");

var features = shows.AsParallel().AsOrdered().Select(stored =>
{
    var show = new Rules.Show(stored[0].Show, stored);
    return (Show: show, Stored: stored.Select(show.Of).ToList());
}).ToList();

report.AppendLine($"Corpus: {backup.Count:N0} podcast episode records, {shows.Count:N0} shows " +
                  $"({shows.Sum(x => x.Count):N0} not removed, {shows.Sum(x => x.Count(e => e.Both)):N0} with both video and audio, " +
                  $"{shows.Sum(x => x.Count(e => e.YouTube && !e.Audio)):N0} video only, " +
                  $"{shows.Sum(x => x.Count(e => e.Audio && !e.YouTube)):N0} audio only).");
report.AppendLine();

// Incidents
var cases = await Incidents.Build(backup, web);
report.AppendLine("## Past incidents");
report.AppendLine();
Header("Incident / upload", "data");
foreach (var item in cases)
{
    var cells = new string[variants.Length];
    if (item.Incoming == null)
    {
        Array.Fill(cells, "n/a");
    }
    else
    {
        var show = new Rules.Show(item.Stored.FirstOrDefault()?.Show ?? item.Incoming.Show, item.Stored);
        var stored = item.Stored.Select(show.Of).ToList();
        var decisions = Rules.Decide(show.Of(item.Incoming), stored,
            c => item.Direction == Late.Video ? !c.Ep.YouTube : !c.Ep.Audio);
        for (var v = 0; v < variants.Length; v++)
        {
            var d = decisions[v];
            var attached = d.Verdict == Verdict.Attach;
            var pass = item.Expected == null ? !attached : attached && d.Target!.Ep.Id == item.Expected;
            cells[v] = (pass ? "pass" : "FAIL") + " " + Describe(d);
        }
    }

    Row($"{item.Ticket} {Cell(item.Label)}", item.Data, cells);
}

report.AppendLine();
report.AppendLine("Cell: pass/FAIL, then what the rules did (A=attach, T=tie so new, 1=one signal so new and not posted, " +
                  "0=new and posted) and the agreeing signals (L length, N number, Ti title, O opening).");
report.AppendLine();

// Experiment A: every both-platform episode offered to the other episodes of its show (its own copy absent).
var scenarios = new (string Name, Func<Features, bool> Lacks)[]
{
    ("any other episode of the show (worst case)", _ => true),
    ("video late: others that really lack YouTube", c => !c.Ep.YouTube),
    ("audio late: others that really lack Spotify and Apple", c => !c.Ep.Audio)
};
var counts = new long[scenarios.Length, variants.Length, 4];
var wrong = new ConcurrentBag<(int Variant, Features Incoming, Features Target, Signals Signals)>();
var likelySame = new long[variants.Length];
long offered = 0;
Parallel.ForEach(features, show =>
{
    foreach (var incoming in show.Stored.Where(x => x.Ep.Both))
    {
        Interlocked.Increment(ref offered);
        for (var s = 0; s < scenarios.Length; s++)
        {
            var decisions = Rules.Decide(incoming, show.Stored, scenarios[s].Lacks);
            for (var v = 0; v < variants.Length; v++)
            {
                var d = decisions[v];
                Interlocked.Increment(ref counts[s, v, (int)d.Verdict]);
                if (s == 0 && d.Verdict == Verdict.Attach)
                {
                    wrong.Add((v, incoming, d.Target!, d.Signals));
                    if (LooksSame(incoming, d.Target!))
                    {
                        Interlocked.Increment(ref likelySame[v]);
                    }
                }
            }
        }
    }
});

report.AppendLine("## Different episodes wrongly attached");
report.AppendLine();
report.AppendLine($"{offered:N0} episodes that have both video and audio, each offered to the other episodes of its show " +
                  "as if it were a new upload whose own counterpart is not stored. Any attach is counted as wrong.");
for (var s = 0; s < scenarios.Length; s++)
{
    report.AppendLine();
    report.AppendLine($"### Candidates: {scenarios[s].Name}");
    report.AppendLine();
    Header("outcome");
    Row("wrongly attached", null, variants.Select((_, v) => Rate(counts[s, v, (int)Verdict.Attach], offered)));
    if (s == 0)
    {
        Row("of which: same title and length within 10s (probably the same recording stored twice)", null,
            variants.Select((_, v) => $"{likelySame[v]:N0}"));
    }

    Row("tie (added as new)", null, variants.Select((_, v) => Rate(counts[s, v, (int)Verdict.Tie], offered)));
    Row("one signal (added, NOT posted)", null,
        variants.Select((_, v) => Rate(counts[s, v, (int)Verdict.NewNoPost], offered)));
    Row("added and posted", null, variants.Select((_, v) => Rate(counts[s, v, (int)Verdict.NewAndPost], offered)));
}

report.AppendLine();

// Experiment C: true pairs with independently written audio text (Apple's public lookup).
var candidates = features
    .Where(f => f.Stored.Count(x => x.Ep.Both && x.Ep.AppleShowId != null) >= 3)
    .OrderBy(f => Stable(f.Stored[0].Ep.Show))
    .Take(appleShows)
    .ToList();
var found = new long[2, 2, variants.Length, 5];
var pairCount = new long[2];
var audioOnlyShows = 0;
var ruledOut = new long[2, 2]; // [confirmed, by length | by number]
var misses = new List<(Features Stored, Features Apple)>();
var done = 0;
const int chosen = 3; // the 30s variant: samples are drawn from it
var wrongPairs = new List<(Features Audio, Features Target, Signals Signals)>();
foreach (var (show, stored) in candidates)
{
    var appleId = stored.First(x => x.Ep.AppleShowId != null).Ep.AppleShowId!.Value;
    var apple = (await web.Apple(appleId, stored[0].Ep.Show))
        .Where(x => x.AppleEpisodeId != null)
        .DistinctBy(x => x.AppleEpisodeId)
        .ToDictionary(x => x.AppleEpisodeId!.Value);
    if (++done % 20 == 0)
    {
        Console.WriteLine($"apple {done}/{candidates.Count}");
    }

    var taken = 0;
    foreach (var item in stored.Where(x => x.Ep.Both && x.Ep.YouTubeId != null).OrderBy(x => Stable(x.Ep.Id)))
    {
        if (taken == 10 || item.Ep.AppleEpisodeId == null ||
            !apple.TryGetValue(item.Ep.AppleEpisodeId.Value, out var audio) ||
            Rules.Normalise(audio.Title) == Rules.Normalise(item.Ep.Title))
        {
            continue;
        }

        taken++;
        var youTubeTitle = await web.YouTubeTitle(item.Ep.YouTubeId!);
        var confirmed = youTubeTitle != null && Rules.Normalise(youTubeTitle) == Rules.Normalise(item.Ep.Title) ? 0 : 1;
        pairCount[confirmed]++;
        var audioSide = show.Of(audio with { Id = item.Ep.Id });
        if (Rules.RuledOut(audioSide, item))
        {
            var lengthAlone = Rules.Gap(audioSide.Ep, item.Ep) > Math.Max(120, 0.03 * Math.Max(audioSide.Ep.Seconds ?? 0, item.Ep.Seconds ?? 0));
            ruledOut[confirmed, lengthAlone ? 0 : 1]++;
        }
        var index = stored.IndexOf(item);
        var replaced = stored.ToList();
        replaced[index] = audioSide;

        // audio late: the Apple text arrives and the video text is stored. video late: the reverse.
        var audioLate = Rules.Decide(audioSide, Without(stored, item).Append(item).ToList(), _ => true);
        var videoLate = Rules.Decide(item, replaced.Where(x => !ReferenceEquals(x, item)).ToList(), _ => true);
        var directions = new[] { videoLate, audioLate };
        for (var direction = 0; direction < 2; direction++)
        {
            for (var v = 0; v < variants.Length; v++)
            {
                var d = directions[direction][v];
                var right = d.Target?.Ep.Id == item.Ep.Id;
                var outcome = d.Verdict switch
                {
                    Verdict.Attach => right ? 0 : 1,
                    Verdict.Tie => 2,
                    Verdict.NewNoPost => 3,
                    _ => 4
                };
                found[confirmed, direction, v, outcome]++;
            }
        }

        if (confirmed == 0 && audioLate[chosen].Verdict == Verdict.Attach && audioLate[chosen].Target!.Ep.Id != item.Ep.Id)
        {
            wrongPairs.Add((audioSide, audioLate[chosen].Target!, audioLate[chosen].Signals));
        }

        if (confirmed == 0 && audioLate[chosen].Verdict != Verdict.Attach)
        {
            misses.Add((item, audioSide));
        }
    }

    if (taken == 0)
    {
        audioOnlyShows++;
    }
}

report.AppendLine("## True pairs missed");
report.AppendLine();
report.AppendLine($"Pairs: a stored episode holding both, against the same episode's text from Apple's public lookup, only where " +
                  $"the two titles differ. {candidates.Count} shows sampled ({candidates.Count - audioOnlyShows} gave pairs). " +
                  $"'Confirmed' means YouTube's public title equals the stored title, so the stored side really is the video's own text " +
                  $"({pairCount[0]:N0} pairs). The other {pairCount[1]:N0} could not be confirmed. Candidates: every episode of the show.");
report.AppendLine();
report.AppendLine($"Ruled out before any signal is read (so no threshold can find them): confirmed pairs {ruledOut[0, 0]:N0} by length " +
                  $"(more than 2 min and 3% apart) and {ruledOut[0, 1]:N0} by episode or part number; unconfirmed {ruledOut[1, 0]:N0} and {ruledOut[1, 1]:N0}.");
foreach (var confirmed in new[] { 0, 1 })
{
    for (var direction = 0; direction < 2; direction++)
    {
        report.AppendLine();
        report.AppendLine($"### {(confirmed == 0 ? "Confirmed" : "Unconfirmed")} pairs, {(direction == 0 ? "video" : "audio")} late");
        report.AppendLine();
        Header("outcome");
        string[] names =
        [
            "attached to the right episode", "attached to the WRONG episode", "missed: tie", "missed: one signal (not posted)",
            "missed: no signal (posted as new)"
        ];
        for (var o = 0; o < names.Length; o++)
        {
            Row(names[o], null, variants.Select((_, v) => Rate(found[confirmed, direction, v, o], pairCount[confirmed])));
        }
    }
}

report.AppendLine();

// Experiment D: single-platform records already stored that the rules would have joined.
var joins = new ConcurrentBag<(int Variant, Features Video, Features Audio, Signals Signals)>();
Parallel.ForEach(features, show =>
{
    foreach (var video in show.Stored.Where(x => x.Ep.YouTube && !x.Ep.Audio))
    {
        var decisions = Rules.Decide(video, show.Stored, c => c.Ep.Audio && !c.Ep.YouTube);
        for (var v = 0; v < variants.Length; v++)
        {
            if (decisions[v].Verdict == Verdict.Attach)
            {
                joins.Add((v, video, decisions[v].Target!, decisions[v].Signals));
            }
        }
    }
});
report.AppendLine("## Stored video-only and audio-only episodes the rules would join");
report.AppendLine();
report.AppendLine("Not scored: these are either duplicates already in the catalogue or false matches. Jon's sample below draws from them.");
report.AppendLine();
Header("count");
Row("pairs", null, variants.Select((_, v) => $"{joins.Count(x => x.Variant == v):N0}"));

// Sample for judging.
detail.AppendLine($"## Sample to judge (length threshold {variants[chosen]})");
detail.AppendLine();
detail.AppendLine("Same episode or not?");
detail.AppendLine();
Sample("Video-only and audio-only episodes the rules would join",
    joins.Where(x => x.Variant == chosen).Select(x => (x.Video, x.Audio, x.Signals)), 12);
Sample("Counted above as wrong attaches (own counterpart absent)",
    wrong.Where(x => x.Variant == chosen && !LooksSame(x.Incoming, x.Target)).Select(x => (x.Incoming, x.Target, x.Signals)), 12);
Sample("True pairs sent to another episode (audio late: incoming Apple text, then what it attached to)",
    wrongPairs.Select(x => (x.Audio, x.Target, x.Signals)), 9);
Sample("True pairs the rules miss (audio late)",
    misses.Select(x => (x.Stored, x.Apple, Signals.None)), 8);

Directory.CreateDirectory(args[1]);
File.WriteAllText(Path.Combine(args[1], "late-publication-replay.md"), report.ToString() + Environment.NewLine + detail);
Console.WriteLine(report.ToString() + detail);
return 0;

void Header(params string[] first)
{
    report.AppendLine("| " + string.Join(" | ", first.Concat(variants.Select(v => v.ToString()))) + " |");
    report.AppendLine("|" + string.Concat(Enumerable.Repeat("---|", first.Length + variants.Length)));
}

void Row(string name, string? second, IEnumerable<string> cells) =>
    report.AppendLine("| " + string.Join(" | ", new[] { name, second }.OfType<string>().Concat(cells)) + " |");

void Sample(string heading, IEnumerable<(Features A, Features B, Signals Signals)> items, int take)
{
    var picked = items.OrderBy(x => Stable(x.A.Ep.Id + x.B.Ep.Id)).Take(take).ToList();
    detail.AppendLine($"### {heading}");
    detail.AppendLine();
    detail.AppendLine("| # | show | one side | other side | lengths | signals |");
    detail.AppendLine("|---|---|---|---|---|---|");
    for (var i = 0; i < picked.Count; i++)
    {
        var (a, b, signals) = picked[i];
        detail.AppendLine($"| {i + 1} | {Cell(a.Ep.Show)} | {Cell(a.Ep.Title)} | {Cell(b.Ep.Title)} | " +
                          $"{Length(a.Ep)} / {Length(b.Ep)} | {(signals == Signals.None ? "-" : Short(signals))} |");
    }

    detail.AppendLine();
}

static List<Features> Without(List<Features> stored, Features item) =>
    stored.Where(x => !ReferenceEquals(x, item)).ToList();

static bool LooksSame(Features a, Features b) =>
    Rules.Normalise(a.Ep.Title) == Rules.Normalise(b.Ep.Title) && Rules.Gap(a.Ep, b.Ep) <= 10;

static string Cell(string text) =>
    System.Net.WebUtility.HtmlDecode(text).Replace("|", "/").Replace("\n", " ").Replace("@", "(at)");

static string Length(Ep ep) => ep.Seconds is { } s ? TimeSpan.FromSeconds(Math.Round(s)).ToString("c") : "?";

static string Rate(long count, long total) => total == 0 ? "-" : $"{count:N0} ({100.0 * count / total:0.0}%)";

static string Short(Signals signals) => string.Join("+", new[]
{
    (Signals.Length, "L"), (Signals.Number, "N"), (Signals.Title, "Ti"), (Signals.Opening, "O")
}.Where(x => signals.HasFlag(x.Item1)).Select(x => x.Item2));

static string Describe(Decision d) => d.Verdict switch
{
    Verdict.Attach => "A " + Short(d.Signals),
    Verdict.Tie => "T " + Short(d.Signals),
    Verdict.NewNoPost => "1 " + Short(d.Signals),
    _ => "0"
};

// Deterministic sampling order across runs (string.GetHashCode is randomised per process).
static uint Stable(string value)
{
    var hash = 2166136261u;
    foreach (var c in value)
    {
        hash = (hash ^ c) * 16777619u;
    }

    return hash;
}
