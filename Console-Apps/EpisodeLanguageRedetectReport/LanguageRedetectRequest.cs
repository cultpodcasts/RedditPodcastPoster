using CommandLine;

namespace EpisodeLanguageRedetectReport;

public class LanguageRedetectRequest
{
    [Option('p', "podcast", Required = false,
        HelpText = "Podcast name or file key; repeatable. Default: every podcast (no built-in list of languages or regions).")]
    public IEnumerable<string> Podcasts { get; set; } = [];

    [Option("unreviewed-language", Required = false,
        HelpText = "ISO code whose function-word list has no native review; repeatable. A detection of such a language is " +
                   "labelled unreviewed, not authoritative. Default when none given: nr, st, tn, ts, ve, nso, ss, da, no.")]
    public IEnumerable<string> UnreviewedLanguages { get; set; } = [];

    [Option("max-episodes-per-podcast", Required = false, Default = 5000,
        HelpText = "Most episodes read per podcast (reading stops there, so cost is bounded).")]
    public int MaxEpisodesPerPodcast { get; set; } = 5000;

    [Option("sample-rows", Required = false, Default = 5,
        HelpText = "Sample rows shown per stored-to-detected language pair.")]
    public int SampleRows { get; set; } = 5;

    [Option("include-all", Required = false, Default = false,
        HelpText = "List every episode in the per-episode section, not only disagreements.")]
    public bool IncludeAll { get; set; }
}
