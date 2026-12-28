using CommandLine;

namespace EpisodeLanguageRedetectApply;

public class LanguageApplyRequest
{
    [Option('p', "podcast", Required = false,
        HelpText = "Podcast name or file key; repeatable. Needed to make a plan: there is no 'all podcasts'.")]
    public IEnumerable<string> Podcasts { get; set; } = [];

    [Option('l', "language", Required = false,
        HelpText = "Target language code to plan for (for example es); repeatable and needed to make a plan.")]
    public IEnumerable<string> Languages { get; set; } = [];

    [Option("plan", Required = true,
        HelpText = "Plan file. With --podcast and --language it is written (never overwritten); otherwise it is read.")]
    public string Plan { get; set; } = string.Empty;

    [Option("apply", Required = false, Default = false,
        HelpText = "Write the plan through the curator PATCH route. Without it nothing is written anywhere but local files.")]
    public bool Apply { get; set; }

    [Option("approval", Required = false,
        HelpText = "The approval phrase the dry run printed for exactly this plan file.")]
    public string? Approval { get; set; }

    [Option("backup-dir", Required = false,
        HelpText = "CosmosDbDownloader folder holding every planned episode: under 12 hours old to apply; the apply's own dump to revert.")]
    public string? BackupDirectory { get; set; }

    [Option("max-per-podcast", Required = false, Default = 25, HelpText = "Most changes allowed for one podcast.")]
    public int MaxPerPodcast { get; set; } = 25;

    [Option("api", Required = false, Default = "https://api.cultpodcasts.com", HelpText = "Curator API base URL.")]
    public string Api { get; set; } = "https://api.cultpodcasts.com";
}
