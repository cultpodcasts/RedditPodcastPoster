using System.Collections.Concurrent;
using System.Text;
using LatePublicationReplay;
using RedditPodcastPoster.Configuration;

if (VersionInfo.TryHandleVersionRequest(args))
{
    return 0;
}

// Read-only replay of proposed late-publication matching rules (#2301, round 2). Changes no production matcher.
// Usage: <backup episode directory> <output directory> <http cache directory> [apple shows per half]
if (args.Length < 3)
{
    Console.Error.WriteLine("usage: <backup-episode-dir> <output-dir> <cache-dir> [apple-shows-per-half]");
    return 1;
}

var half = args.Length > 3 ? int.Parse(args[3]) : 150;
var web = new Public(args[2]);
var report = new StringBuilder();

const Match title = Match.Title;
const Match rare = Match.Title | Match.TitleRareWords;
const Match inDescription = Match.Title | Match.TitleInDescription;
const Match opening = Match.Opening;
const Match run8 = Match.Opening | Match.Run8;
Config Current(string name, Match t = title, Match o = opening) => new(name, 120, 0.03, t, o);
Config NoVeto(string name, Match t = title, Match o = opening) => new(name, null, 0, t, o);
Config Wide(string name, Match t = title, Match o = opening) => new(name, 600, 0.2, t, o);

Config[] configs =
[
    Current("R1 round 1") with { BracketParts = false },
    Current("BASE +[3/6]"),
    new("V5 veto 5min/10%", 300, 0.1, title, opening),
    Wide("V10 veto 10min/20%"),
    NoVeto("V0 no length veto"),
    Current("O8 8-word run", o: run8),
    Current("O5 5-word run", o: Match.Opening | Match.Run8 | Match.Run5),
    Current("OS any sentence", o: Match.Opening | Match.AnySentence),
    Current("OW rare words", o: Match.Opening | Match.RareWords),
    Current("TR 2 rare title words", t: rare),
    Current("TD title in description", t: inDescription),
    NoVeto("C1 V0+O8", o: run8),
    NoVeto("C2 V0+O8+TR", rare, run8),
    NoVeto("C3 V0+O8+TR+OW", rare, run8 | Match.RareWords),
    NoVeto("C4 V0+O8+TR+OW+TD", rare | Match.TitleInDescription, run8 | Match.RareWords),
    Wide("C5 V10+O8+TR+OW", rare, run8 | Match.RareWords),
    Current("P1 add O8", o: run8) with { EachKindAlone = true },
    Current("P2 add OW", o: Match.Opening | Match.RareWords) with { EachKindAlone = true },
    Current("P3 add TR", t: rare) with { EachKindAlone = true },
    Current("P4 add TD", t: inDescription) with { EachKindAlone = true },
    Current("P5 add all", rare | Match.TitleInDescription, run8 | Match.AnySentence | Match.RareWords) with { EachKindAlone = true },
    new Config("P6 V5+add OW+TR", 300, 0.1, rare, Match.Opening | Match.RareWords) { EachKindAlone = true },
    new Config("P7 V5+add all", 300, 0.1, rare | Match.TitleInDescription, run8 | Match.AnySentence | Match.RareWords) { EachKindAlone = true },
    NoVeto("P8 V0+add all", rare | Match.TitleInDescription, run8 | Match.AnySentence | Match.RareWords) with { EachKindAlone = true }
];
const int baseline = 1;

var backup = Backup.Load(args[0]);
var shows = backup
    .Where(x => !x.Ep.Removed)
    .GroupBy(x => x.PodcastId)
    .Select(g => g.Select(x => x.Ep).ToList())
    .OrderBy(g => g[0].Show, StringComparer.Ordinal)
    .ToList();
Console.WriteLine($"{backup.Count} records, {shows.Count} shows");
// Features are built per show and dropped again: holding them for the whole catalogue does not fit in memory.
static (Rules.Show Show, List<Features> Stored) Prepare(List<Ep> records)
{
    var show = new Rules.Show(records[0].Show, records);
    return (show, records.Select(show.Of).ToList());
}

// Incidents
var cases = await Incidents.Build(backup, web);
var incidentCells = new List<(Case Case, string[] Cells)>();
foreach (var item in cases)
{
    var cells = new string[configs.Length];
    Array.Fill(cells, "n/a");
    if (item.Incoming != null)
    {
        var show = new Rules.Show(item.Stored.FirstOrDefault()?.Show ?? item.Incoming.Show, item.Stored);
        var stored = item.Stored.Select(show.Of).ToList();
        var decisions = Rules.Decide(show.Of(item.Incoming), stored,
            [c => item.Direction == Late.Video ? !c.Ep.YouTube : !c.Ep.Audio], configs);
        for (var c = 0; c < configs.Length; c++)
        {
            var d = decisions[0, c];
            var attached = d.Verdict == Verdict.Attach;
            var pass = item.Expected == null ? !attached : attached && d.Target!.Ep.Id == item.Expected;
            cells[c] = (pass ? "pass " : "FAIL ") + Describe(d);
        }
    }

    incidentCells.Add((item, cells));
}

Console.WriteLine("incidents done");

// Every both-platform episode offered to the rest of its show (its own counterpart absent).
Func<Features, bool>[] scenarios = [_ => true, c => !c.Ep.YouTube, c => !c.Ep.Audio];
var verdicts = new long[scenarios.Length, configs.Length, 4];
var copies = new long[configs.Length];
var wrong = new ConcurrentBag<(int Config, Ep Incoming, Ep Target, Signals Signals)>();
long offered = 0;
var joins = new ConcurrentBag<(int Config, Ep Video, Ep Audio, Signals Signals)>();
var relevant = shows.Where(s => s.Any(e => e.Both) || (s.Any(e => e.YouTube) && s.Any(e => e.Audio)));
Parallel.ForEach(relevant, new ParallelOptions { MaxDegreeOfParallelism = 6 }, records =>
{
    var show = Prepare(records);
    foreach (var incoming in show.Stored.Where(x => x.Ep.Both))
    {
        Interlocked.Increment(ref offered);
        var decisions = Rules.Decide(incoming, show.Stored, scenarios, configs);
        for (var c = 0; c < configs.Length; c++)
        {
            for (var s = 0; s < scenarios.Length; s++)
            {
                Interlocked.Increment(ref verdicts[s, c, (int)decisions[s, c].Verdict]);
            }

            var d = decisions[0, c];
            if (d.Verdict == Verdict.Attach)
            {
                wrong.Add((c, incoming.Ep, d.Target!.Ep, d.Signals));
                if (LooksSame(incoming.Ep, d.Target!.Ep))
                {
                    Interlocked.Increment(ref copies[c]);
                }
            }
        }
    }

    // Stored video-only episodes that the rules would join to a stored audio-only one.
    foreach (var video in show.Stored.Where(x => x.Ep.YouTube && !x.Ep.Audio))
    {
        var decisions = Rules.Decide(video, show.Stored, [c => c.Ep.Audio && !c.Ep.YouTube], configs);
        for (var c = 0; c < configs.Length; c++)
        {
            if (decisions[0, c].Verdict == Verdict.Attach)
            {
                joins.Add((c, video.Ep, decisions[0, c].Target!.Ep, decisions[0, c].Signals));
            }
        }
    }
});
Console.WriteLine("catalogue done");

// True pairs with independently written audio text (Apple's public lookup). Sets: 0 = the shows round 1 sampled
// (used to choose rules), 1 = the next shows (never used to choose), 2 = pairs YouTube's title could not confirm.
var candidates = shows
    .Where(s => s.Count(x => x.Both && x.AppleShowId != null) >= 3)
    .OrderBy(s => Stable(s[0].Show))
    .Take(half * 2)
    .ToList();
var found = new long[3, configs.Length, 5]; // right, wrong, second copy, tie+one signal, no signal
var pairCount = new long[3];
var gaps = new long[4, 2]; // [gap bucket, audio longer | audio not longer]
var pairs = new List<(int Set, Ep Video, Ep Audio, Verdict[] Verdicts)>();
for (var n = 0; n < candidates.Count; n++)
{
    var (show, stored) = Prepare(candidates[n]);
    var appleId = stored.First(x => x.Ep.AppleShowId != null).Ep.AppleShowId!.Value;
    var apple = (await web.Apple(appleId, stored[0].Ep.Show))
        .Where(x => x.AppleEpisodeId != null)
        .DistinctBy(x => x.AppleEpisodeId)
        .ToDictionary(x => x.AppleEpisodeId!.Value);
    if ((n + 1) % 25 == 0)
    {
        Console.WriteLine($"apple {n + 1}/{candidates.Count}");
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
        var confirmed = youTubeTitle != null && Rules.Normalise(youTubeTitle) == Rules.Normalise(item.Ep.Title);
        var set = !confirmed ? 2 : n < half ? 0 : 1;
        pairCount[set]++;
        var audioSide = show.Of(audio with { Id = item.Ep.Id });
        var others = stored.Where(x => !ReferenceEquals(x, item)).ToList();
        if (confirmed && Rules.Gap(audioSide.Ep, item.Ep) is { } gap)
        {
            var longer = Math.Max(audioSide.Ep.Seconds!.Value, item.Ep.Seconds!.Value);
            var bucket = gap <= Math.Max(120, 0.03 * longer) ? 0 : gap <= 300 ? 1 : gap <= 600 ? 2 : 3;
            gaps[bucket, audioSide.Ep.Seconds > item.Ep.Seconds ? 0 : 1]++;
        }

        // audio late: the Apple text arrives and the video text is stored. video late: the reverse.
        var audioLate = Rules.Decide(audioSide, [.. others, item], [_ => true], configs);
        var videoLate = Rules.Decide(item, [.. others, audioSide], [_ => true], configs);
        foreach (var (directionIndex, decisions) in new[] { videoLate, audioLate }.Index())
        {
            var incoming = directionIndex == 0 ? item : audioSide;
            for (var c = 0; c < configs.Length; c++)
            {
                var d = decisions[0, c];
                var outcome = d.Verdict switch
                {
                    Verdict.Attach when d.Target!.Ep.Id == item.Ep.Id => 0,
                    Verdict.Attach => LooksSame(incoming.Ep, d.Target!.Ep) ? 2 : 1,
                    Verdict.Tie or Verdict.NewNoPost => 3,
                    _ => 4
                };
                found[set, c, outcome]++;
            }
        }

        pairs.Add((set, item.Ep, audioSide.Ep, Enumerable.Range(0, configs.Length).Select(c => audioLate[0, c].Verdict).ToArray()));
    }
}

// Report
report.AppendLine("Length signal fixed at Jon's choice: within 10s, and no other episode of the show that close.");
report.AppendLine();
report.AppendLine("## Rule sets");
report.AppendLine();
report.AppendLine("- R1: round 1 (veto more than the greater of 2 min and 3%). BASE: R1 plus reading `[3/6]` as a part number. Every other set includes it.");
report.AppendLine("- V5 / V10 / V0: looser or no length veto.");
report.AppendLine("- O8 / O5: opening also agrees when the first 100 words of each (boilerplate removed) share a run of 8 / 5 words. OS: any identical sentence anywhere. OW: 5 or more shared words that at most 2 episodes of the show use (and 30% of the smaller set).");
report.AppendLine("- TR: title also agrees on 2 shared words that at most 2 titles of the show use. TD: or 80% (3 or more) of one title's words appear in the other's first 100 description words.");
report.AppendLine("- C1 to C5: combinations. Attach still needs two signals, and a title or opening still counts only when one stored episode agrees.");
report.AppendLine("- P1 to P8: the same looser kinds, each judged unique on its own, so a looser kind adds a signal and never takes one away. P6 and P7 also use the 5min/10% veto, P8 none.");
report.AppendLine();
report.AppendLine("## Summary");
report.AppendLine();
var confirmedPairs = pairCount[0] + pairCount[1];
report.AppendLine($"True pairs: {pairCount[0]} confirmed pairs from the shows round 1 sampled (rules chosen on these), {pairCount[1]} from the next shows " +
                  $"(never used to choose), {pairCount[2]} unconfirmed; each counted video late and audio late. Wrong attach on offered uploads: {offered:N0} " +
                  "episodes, own counterpart absent.");
report.AppendLine();
report.AppendLine("| rule set | pairs attached: chosen-on | pairs attached: fresh | pairs to another episode (all confirmed) | to a second copy | missed, held (1 signal or tie) | missed, POSTED (0 signals) | wrong: worst case | of which same title+length | wrong: video late | wrong: audio late | new upload held: video late | audio late |");
report.AppendLine("|---|---|---|---|---|---|---|---|---|---|---|---|---|");
for (var c = 0; c < configs.Length; c++)
{
    long Sum(int outcome) => found[0, c, outcome] + found[1, c, outcome];
    report.AppendLine($"| {configs[c].Name} | {Percent(found[0, c, 0], 2 * pairCount[0])} | {Percent(found[1, c, 0], 2 * pairCount[1])} | " +
                      $"{Rate(Sum(1), 2 * confirmedPairs)} | {Rate(Sum(2), 2 * confirmedPairs)} | {Rate(Sum(3), 2 * confirmedPairs)} | {Rate(Sum(4), 2 * confirmedPairs)} | " +
                      $"{Rate(verdicts[0, c, 3], offered)} | {copies[c]} | {verdicts[1, c, 3]} ({Percent(verdicts[1, c, 3], offered)}) | {verdicts[2, c, 3]} ({Percent(verdicts[2, c, 3], offered)}) | " +
                      $"{Percent(verdicts[1, c, 1] + verdicts[1, c, 2], offered)} | {Percent(verdicts[2, c, 1] + verdicts[2, c, 2], offered)} |");
}

report.AppendLine();
report.AppendLine("## Unconfirmed pairs");
report.AppendLine();
report.AppendLine("| rule set | attached | to another episode | to a second copy | held | posted |");
report.AppendLine("|---|---|---|---|---|---|");
for (var c = 0; c < configs.Length; c++)
{
    report.AppendLine($"| {configs[c].Name} | " +
                      string.Join(" | ", Enumerable.Range(0, 5).Select(o => Percent(found[2, c, o], 2 * pairCount[2]))) + " |");
}

report.AppendLine();
report.AppendLine("## How far apart the lengths of confirmed pairs are");
report.AppendLine();
report.AppendLine("| difference | Apple audio longer | video longer or equal |");
report.AppendLine("|---|---|---|");
string[] buckets = ["within 2 min or 3%", "beyond that, up to 5 min", "5 to 10 min", "over 10 min"];
for (var b = 0; b < buckets.Length; b++)
{
    report.AppendLine($"| {buckets[b]} | {gaps[b, 0]} | {gaps[b, 1]} |");
}

report.AppendLine();
report.AppendLine("## Past incidents");
report.AppendLine();
report.AppendLine("| Incident / upload | " + string.Join(" | ", configs.Select(c => c.Name.Split(' ')[0])) + " |");
report.AppendLine("|" + string.Concat(Enumerable.Repeat("---|", configs.Length + 1)));
foreach (var (item, cells) in incidentCells)
{
    report.AppendLine($"| {item.Ticket} {Cell(item.Label)} | " + string.Join(" | ", cells) + " |");
}

report.AppendLine();
report.AppendLine("## Stored video-only and audio-only episodes each set would join");
report.AppendLine();
report.AppendLine("| " + string.Join(" | ", configs.Select(c => c.Name.Split(' ')[0])) + " |");
report.AppendLine("|" + string.Concat(Enumerable.Repeat("---|", configs.Length)));
report.AppendLine("| " + string.Join(" | ", configs.Select((_, c) => joins.Count(j => j.Config == c).ToString())) + " |");

// Samples for each combination against BASE.
foreach (var chosen in new[] { 2, 17, 20, 21, 22 })
{
    report.AppendLine();
    report.AppendLine($"## Samples: {configs[chosen].Name} against BASE");
    var baseJoins = joins.Where(j => j.Config == baseline).Select(j => j.Video.Id + j.Audio.Id).ToHashSet();
    Sample("Stored pairs it would newly join",
        joins.Where(j => j.Config == chosen && !baseJoins.Contains(j.Video.Id + j.Audio.Id))
            .Select(j => (j.Video, j.Audio, j.Signals)), 10);
    var baseWrong = wrong.Where(w => w.Config == baseline).Select(w => w.Incoming.Id + w.Target.Id).ToHashSet();
    Sample("New wrong attaches (own counterpart absent)",
        wrong.Where(w => w.Config == chosen && !baseWrong.Contains(w.Incoming.Id + w.Target.Id) &&
                         !LooksSame(w.Incoming, w.Target))
            .Select(w => (w.Incoming, w.Target, w.Signals)), 10);
    Sample("Confirmed pairs still posted as new (no signal, audio late)",
        pairs.Where(p => p.Set < 2 && p.Verdicts[chosen] == Verdict.NewAndPost)
            .Select(p => (p.Video, p.Audio, Signals.None)), 8);
}

Directory.CreateDirectory(args[1]);
File.WriteAllText(Path.Combine(args[1], "late-publication-replay-round2.md"), report.ToString());
Console.WriteLine("written");
return 0;

void Sample(string heading, IEnumerable<(Ep A, Ep B, Signals Signals)> items, int take)
{
    var all = items.ToList();
    var picked = all.OrderBy(x => Stable(x.A.Id + x.B.Id)).Take(take).ToList();
    report.AppendLine();
    report.AppendLine($"### {heading} ({all.Count} in all)");
    report.AppendLine();
    report.AppendLine("| # | show | one side | other side | lengths | signals |");
    report.AppendLine("|---|---|---|---|---|---|");
    for (var i = 0; i < picked.Count; i++)
    {
        var (a, b, signals) = picked[i];
        report.AppendLine($"| {i + 1} | {Cell(a.Show)} | {Cell(a.Title)} | {Cell(b.Title)} | " +
                          $"{Length(a)} / {Length(b)} | {(signals == Signals.None ? "-" : Short(signals))} |");
    }
}

static bool LooksSame(Ep a, Ep b) => Rules.Normalise(a.Title) == Rules.Normalise(b.Title) && Rules.Gap(a, b) <= 10;

static string Cell(string text) =>
    System.Net.WebUtility.HtmlDecode(text).Replace("|", "/").Replace("\n", " ").Replace("@", "(at)");

static string Length(Ep ep) => ep.Seconds is { } s ? TimeSpan.FromSeconds(Math.Round(s)).ToString("c") : "?";

static string Percent(long count, long total) => total == 0 ? "-" : $"{100.0 * count / total:0.0}%";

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
