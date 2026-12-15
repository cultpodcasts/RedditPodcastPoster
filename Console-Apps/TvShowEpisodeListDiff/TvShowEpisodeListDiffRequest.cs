using CommandLine;

namespace TvShowEpisodeListDiff;

public class TvShowEpisodeListDiffRequest
{
    [Option("tv-show-id", Separator = ',',
        HelpText = "TV show ids to diff (comma-separated). Omit with --all to diff every show with a TheTVDB id.")]
    public IEnumerable<Guid> TvShowIds { get; set; } = [];

    [Option("all", Default = false, HelpText = "Diff every non-removed TV show that has a TheTVDB series id.")]
    public bool All { get; set; }

    [Option("include-specials", Default = false, HelpText = "Report season 0 (specials) as candidates.")]
    public bool IncludeSpecials { get; set; }

    [Option("json", Default = false, HelpText = "Write the reports as JSON instead of text.")]
    public bool Json { get; set; }
}
