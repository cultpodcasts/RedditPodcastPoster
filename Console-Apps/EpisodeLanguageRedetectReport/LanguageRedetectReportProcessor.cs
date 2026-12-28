using System.Globalization;
using Microsoft.Extensions.Logging;
using RedditPodcastPoster.Models.Cosmos;
using RedditPodcastPoster.Models.Podcasts;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using RedditPodcastPoster.UrlSubmission.Languages;

namespace EpisodeLanguageRedetectReport;

/// <summary>Only the fields the report needs, so each read is a projected, single-partition query.</summary>
public class EpisodeLanguageRow
{
    public Guid Id { get; set; }
    public string Title { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public string? Language { get; set; }
}

/// <summary>
/// Read-only report (#1957 slice A): each not-removed episode's stored <c>Language</c> beside what
/// <see cref="ICatalogueLanguageDetector"/> detects from its title and description. It never saves, patches,
/// deletes or posts: the only repository calls are reads. Stored null is English and is never replaced by the
/// podcast default; a null detection is "undetected", never a mismatch; a detection of a language without a
/// native-reviewed word list is labelled unreviewed. YouTube's declared language is not used at all.
/// </summary>
public class LanguageRedetectReportProcessor(
    IPodcastRepository podcastRepository,
    IEpisodeRepository episodeRepository,
    ICatalogueLanguageDetector detector,
    ILogger<LanguageRedetectReportProcessor> logger)
{
    public const int ExitOk = 0;
    public const int ExitNoPodcastResolved = 2;

    public async Task<int> Run(LanguageRedetectRequest request, TextWriter output, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(output);

        var unreviewed = request.UnreviewedLanguages.Any()
            ? new HashSet<string>(request.UnreviewedLanguages.Select(l => l.Trim()), StringComparer.OrdinalIgnoreCase)
            : (IReadOnlySet<string>)LanguageComparison.DefaultUnreviewed;

        var podcasts = await ResolvePodcasts(request, output, cancellationToken);
        if (podcasts.Count == 0)
        {
            return ExitNoPodcastResolved;
        }

        var classifier = new LanguageRedetectClassifier(episodeRepository, detector);
        var results = new List<LanguagePodcastResult>(podcasts.Count);
        foreach (var podcast in podcasts)
        {
            results.Add(await classifier.Read(
                podcast, request.MaxEpisodesPerPodcast, unreviewed, cancellationToken));
        }

        Write(output, request, unreviewed, results);
        logger.LogInformation(
            "EpisodeLanguageRedetectReport: {Podcasts} podcasts; {Episodes} episodes read. Read-only: nothing written.",
            results.Count, results.Sum(r => r.Rows.Count));
        return ExitOk;
    }

    private async Task<IReadOnlyList<Podcast>> ResolvePodcasts(
        LanguageRedetectRequest request, TextWriter output, CancellationToken cancellationToken)
    {
        var names = request.Podcasts.Where(n => !string.IsNullOrWhiteSpace(n)).Select(n => n.Trim()).Distinct().ToArray();
        if (names.Length == 0)
        {
            // A removed podcast is only reported when it is named.
            var all = (await podcastRepository.GetAllBy(_ => true).ToListAsync(cancellationToken))
                .Where(p => !p.IsRemoved())
                .ToList();
            if (all.Count == 0)
            {
                await output.WriteLineAsync("No podcasts found.");
            }

            return all.OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase).ToList();
        }

        var found = new Dictionary<Guid, Podcast>();
        foreach (var name in names)
        {
            var fileKey = FileKeyFactory.GetFileKey(name);
            var matches = await podcastRepository
                .GetAllBy(x => x.Name == name || x.FileKey == name || x.FileKey == fileKey)
                .ToListAsync(cancellationToken);
            if (matches.Count == 0)
            {
                await output.WriteLineAsync($"No podcast named or keyed '{name}'.");
            }

            foreach (var match in matches)
            {
                found[match.Id] = match;
            }
        }

        return found.Values.OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static void Write(
        TextWriter output, LanguageRedetectRequest request, IReadOnlySet<string> unreviewed, IReadOnlyList<LanguagePodcastResult> results)
    {
        var inv = CultureInfo.InvariantCulture;
        output.WriteLine("Episode language re-detection report (#1957 slice A). READ-ONLY: nothing is written or changed.");
        output.WriteLine(
            "Stored = Episode.Language (null is shown as English and is never replaced by the podcast default). " +
            "Detected = CatalogueLanguageDetector on episode title and description; null means English or not confident " +
            "and is reported as 'undetected', never as a mismatch. YouTube's declared language is not used.");
        output.WriteLine(
            "The detector exposes no numeric confidence; evidence is the matched words or script per field, graded (#1972) by distinct matched words (short or common words carry no weight), word length, title match and podcast-level agreement. " +
            "A disagreement graded weak is labelled 'disagree, weak evidence' and is not authoritative. " +
            $"Unreviewed languages (word lists lacking native review): {string.Join(", ", unreviewed.Order(StringComparer.Ordinal))}. " +
            "A disagreement on those is labelled unreviewed and is not authoritative.");
        output.WriteLine($"Podcasts: {results.Count}; episodes read: {results.Sum(r => r.Rows.Count)}; cap per podcast: {request.MaxEpisodesPerPodcast}.");
        output.WriteLine();

        output.WriteLine("== Per podcast ==");
        foreach (var r in results)
        {
            var counts = CountVerdicts(r.Rows);
            output.WriteLine(
                $"{r.Podcast.Name}{(r.Podcast.IsRemoved() ? " (removed)" : string.Empty)} ({r.Podcast.Id}); podcast default language: {LanguageComparison.StoredLabel(r.Podcast.Language)}; " +
                $"episodes {r.Rows.Count}{(r.Truncated ? " (CAPPED, more exist)" : string.Empty)}; " +
                $"agree {counts[LanguageVerdict.Agree]}; disagree {counts[LanguageVerdict.Disagree]}; " +
                $"disagree-unreviewed {counts[LanguageVerdict.DisagreeUnreviewed]}; undetected {counts[LanguageVerdict.Undetected]}; " +
                $"disagree-weak {counts[LanguageVerdict.DisagreeWeak]}");
            output.WriteLine("    stored: " + Tally(r.Rows.Select(x => LanguageComparison.StoredCode(x.Stored))));
            output.WriteLine("    detected: " + Tally(r.Rows.Where(x => x.Detected is not null).Select(x => x.Detected!)));
        }

        var all = results.SelectMany(r => r.Rows).ToList();
        output.WriteLine();
        output.WriteLine("== Per language (all podcasts, counts only; no default is recommended) ==");
        output.WriteLine("stored: " + Tally(all.Select(x => LanguageComparison.StoredCode(x.Stored))));
        output.WriteLine("detected: " + Tally(all.Where(x => x.Detected is not null).Select(x => x.Detected!)) +
                         $", undetected: {all.Count(x => x.Verdict == LanguageVerdict.Undetected)}");

        output.WriteLine();
        output.WriteLine("== Disagreements by stored -> detected pair (with sample rows) ==");
        var pairs = results
            .SelectMany(r => r.Rows.Where(x => x.Verdict is LanguageVerdict.Disagree or LanguageVerdict.DisagreeUnreviewed or LanguageVerdict.DisagreeWeak)
                .Select(x => (r.Podcast, Row: x)))
            .GroupBy(x => (Stored: LanguageComparison.StoredCode(x.Row.Stored), x.Row.Detected, x.Row.Verdict))
            .OrderByDescending(g => g.Count());
        foreach (var pair in pairs)
        {
            var label = pair.Key.Verdict switch
            {
                LanguageVerdict.DisagreeUnreviewed => " [UNREVIEWED word list: not authoritative]",
                LanguageVerdict.DisagreeWeak => " [WEAK evidence: not authoritative]",
                _ => string.Empty
            };
            output.WriteLine($"{pair.Key.Stored} -> {pair.Key.Detected}: {pair.Count()}{label}");
            foreach (var sample in pair.Take(Math.Max(0, request.SampleRows)))
            {
                output.WriteLine($"    {sample.Podcast.Name} | {sample.Row.Title} ({sample.Row.Id}) | {sample.Row.Evidence} | {sample.Row.Grade}");
            }
        }

        output.WriteLine();
        output.WriteLine(request.IncludeAll ? "== Episodes (all) ==" : "== Episodes (disagreements only; --include-all lists every episode) ==");
        foreach (var r in results)
        {
            foreach (var row in r.Rows.Where(x => request.IncludeAll || x.Verdict is LanguageVerdict.Disagree or LanguageVerdict.DisagreeUnreviewed or LanguageVerdict.DisagreeWeak))
            {
                var label = row.Verdict switch { LanguageVerdict.DisagreeUnreviewed => "disagree, unreviewed", LanguageVerdict.DisagreeWeak => "disagree, weak evidence", _ => row.Verdict.ToString().ToLowerInvariant() };
                output.WriteLine(string.Format(
                    inv,
                    "[{0}] {1} | podcast default {2} | stored {3} | detected {4} | {5} ({6}) | {7} | {8}",
                    label, r.Podcast.Name,
                    LanguageComparison.StoredLabel(r.Podcast.Language), LanguageComparison.StoredLabel(row.Stored),
                    row.Detected ?? "undetected", row.Title, row.Id, row.Evidence, row.Grade));
            }
        }

        output.WriteLine();
        output.WriteLine("Nothing was changed. Re-categorisation is a separate, reviewed apply (slice B).");
    }

    private static Dictionary<LanguageVerdict, int> CountVerdicts(IEnumerable<LanguageRow> rows)
    {
        var counts = Enum.GetValues<LanguageVerdict>().ToDictionary(v => v, _ => 0);
        foreach (var row in rows)
        {
            counts[row.Verdict]++;
        }

        return counts;
    }

    private static string Tally(IEnumerable<string> codes) =>
        string.Join(", ", codes.GroupBy(c => c).OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.Ordinal)
            .Select(g => $"{g.Key} {g.Count()}"));
}
