using CommandLine;

namespace HydrateEpisodePodcastProjections;

public class HydrateEpisodePodcastProjectionsRequest
{
    [Option('a', "apply", Required = false, Default = false,
        HelpText = "Write Cosmos: SetPodcastProperties + Save on lagging episodes. Default is dry-run (report only). " +
                   "Do not use against production without explicit approval.")]
    public bool Apply { get; set; }

    [Option('p', "podcast-id", Required = false,
        HelpText = "Optional podcast GUID to scan only that podcast's episodes.")]
    public Guid? PodcastId { get; set; }

    [Option("sample-limit", Required = false, Default = 20,
        HelpText = "Max sample episode ids to log (0 = unlimited).")]
    public int SampleLimit { get; set; } = 20;
}
