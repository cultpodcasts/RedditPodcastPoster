using CommandLine;

namespace RemovedContentReport;

public class RemovedContentReportRequest
{
    [Option('i', "podcast-id", Required = false, HelpText = "Podcast GUID. Give this or --podcast.")]
    public Guid? PodcastId { get; set; }

    [Option('p', "podcast", Required = false,
        HelpText = "Exact podcast name, or its file key (for example 'jenesis_productions'). Must match exactly one podcast.")]
    public string? Podcast { get; set; }

    [Option("max-quota-units", Required = false, Default = 50,
        HelpText = "Most YouTube quota units to spend (one videos.list call of up to 50 ids is one unit). Videos beyond the budget are reported NotChecked.")]
    public int MaxQuotaUnits { get; set; } = 50;

    [Option("skip-thumbnails", Required = false, Default = false,
        HelpText = "Do not probe the stored YouTube thumbnails (weak signal; no quota, one small GET each).")]
    public bool SkipThumbnails { get; set; }

    [Option("include-all", Required = false, Default = false,
        HelpText = "Also list Available and Unknown episodes. By default only likely-removed and partially unavailable ones are listed.")]
    public bool IncludeAll { get; set; }
}
