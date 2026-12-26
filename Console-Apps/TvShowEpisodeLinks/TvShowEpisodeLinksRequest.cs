using CommandLine;

namespace TvShowEpisodeLinks;

public class TvShowEpisodeLinksRequest
{
    [Option("tv-show-id", Required = true, HelpText = "The TV show whose HBO Max watch link is read.")]
    public Guid TvShowId { get; set; }

    [Option("apply", Default = false, HelpText = "Write the links. Without it nothing is written.")]
    public bool Apply { get; set; }
}
