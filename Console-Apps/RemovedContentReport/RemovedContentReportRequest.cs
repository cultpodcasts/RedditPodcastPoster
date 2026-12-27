using CommandLine;

namespace RemovedContentReport;

public class RemovedContentReportRequest
{
    [Option('i', "podcast-id", Required = false, HelpText = "Podcast GUID (same as --type podcast --id).")]
    public Guid? PodcastId { get; set; }

    [Option('p', "podcast", Required = false,
        HelpText = "Exact podcast name, or its file key (for example 'jenesis_productions'). Must match exactly one podcast.")]
    public string? Podcast { get; set; }

    [Option('t', "type", Required = false,
        HelpText = "Series type: podcast (default), tv-show, news-organisation or news-show.")]
    public string? Type { get; set; }

    [Option('n', "name", Required = false,
        HelpText = "Exact series name or file key, within --type. Must match exactly one.")]
    public string? Name { get; set; }

    [Option("id", Required = false, HelpText = "Series GUID, within --type. Never a short id.")]
    public Guid? Id { get; set; }

    [Option("spot-check", Required = false, Default = false,
        HelpText = "Check a random sample of recent and older items across live podcasts, TV shows and news organisations. Takes no series selector. Report only.")]
    public bool SpotCheck { get; set; }

    [Option("sample-size", Required = false, Default = 40,
        HelpText = "Spot check: most items to check, half recent and half older.")]
    public int SampleSize { get; set; } = 40;

    [Option("recent-days", Required = false, Default = 90,
        HelpText = "Spot check: an item released within this many days counts as recent.")]
    public int RecentDays { get; set; } = 90;

    [Option("max-series", Required = false, Default = 60,
        HelpText = "Spot check: most series to read from Cosmos (one recent and one older item are taken from each).")]
    public int MaxSeries { get; set; } = 60;

    [Option("seed", Required = false,
        HelpText = "Spot check: repeat an earlier sample (the report prints the seed it used).")]
    public int? Seed { get; set; }

    [Option("check-spotify", Required = false, Default = false,
        HelpText = "Ask Spotify whether each held episode id still exists, for items not available on YouTube.")]
    public bool CheckSpotify { get; set; }

    [Option("check-apple", Required = false, Default = false,
        HelpText = "Ask Apple whether each held episode id still exists, for items not available on YouTube.")]
    public bool CheckApple { get; set; }

    [Option("max-spotify-checks", Required = false, Default = 50,
        HelpText = "Most Spotify episode requests in one run (newest first); the rest are NotChecked.")]
    public int MaxSpotifyChecks { get; set; } = 50;

    [Option("max-apple-checks", Required = false, Default = 50,
        HelpText = "Most Apple episode requests in one run (newest first); the rest are NotChecked.")]
    public int MaxAppleChecks { get; set; } = 50;

    [Option("max-quota-units", Required = false, Default = 50,
        HelpText = "Most YouTube quota units to spend (one videos.list call of up to 50 ids is one unit). Videos beyond the budget are reported NotChecked.")]
    public int MaxQuotaUnits { get; set; } = 50;

    [Option("max-thumbnail-probes", Required = false, Default = 200,
        HelpText = "Most stored YouTube thumbnails to probe (newest first, 4 at a time); the rest are NotChecked. A 429 or 5xx counts as a failed check.")]
    public int MaxThumbnailProbes { get; set; } = 200;

    [Option("skip-thumbnails", Required = false, Default = false,
        HelpText = "Do not probe the stored YouTube thumbnails (weak signal; no quota, one small GET each).")]
    public bool SkipThumbnails { get; set; }

    [Option("include-all", Required = false, Default = false,
        HelpText = "Also list Available and Unknown episodes. By default only likely-removed and partially unavailable ones are listed.")]
    public bool IncludeAll { get; set; }

    [Option("availability-audit", Required = false,
        HelpText = "Check the video ids in these search catalogue export files (JSON) instead of one podcast. Opens no database.")]
    public IEnumerable<string> AvailabilityAudit { get; set; } = [];

    [Option("results", Required = false, Default = "youtube-availability.jsonl",
        HelpText = "Audit: file of answers already had. A later run resumes from it.")]
    public string Results { get; set; } = "youtube-availability.jsonl";

    [Option("max-checks", Required = false, Default = 3000, HelpText = "Audit: most oEmbed calls in one run.")]
    public int MaxChecks { get; set; } = 3000;

    [Option("delay-ms", Required = false, Default = 1200,
        HelpText = "Audit: pause between oEmbed calls; never less than 1200.")]
    public int DelayMilliseconds { get; set; } = 1200;

    [Option("second-check", Required = false, Default = false,
        HelpText = "Audit: ask videos.list about refused videos only (capped by --max-quota-units), to tell private or removed from embedding disabled.")]
    public bool SecondCheck { get; set; }
}
