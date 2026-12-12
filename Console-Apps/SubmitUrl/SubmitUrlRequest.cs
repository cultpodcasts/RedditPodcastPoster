using CommandLine;

namespace SubmitUrl;

public class SubmitUrlRequest
{
    [Option('y', "skip-youtube-url-enrichment", Required = false, HelpText = "Skip YouTube-Url resolving",
        Default = false)]
    public bool SkipYouTubeUrlResolving { get; set; }

    [Option('f', "submit-urls-in-file", Required = false, Default = false, HelpText = "Use urls in provided file")]
    public bool SubmitUrlsInFile { get; set; }

    [Value(0, MetaName = "url or file", HelpText = "The Url or file containing Urls to submit (omit when using --episode-id)",
        Required = false)]
    public string? UrlOrFile { get; set; }

    [Option('e', "episode-id", Required = false,
        HelpText = "Existing episode id(s) to refresh from stored streaming services.*.url (requires -r; repeatable)")]
    public IEnumerable<Guid>? EpisodeIds { get; set; }

    [Option('p', "podcastid", Required = false, HelpText = "The Id of the podcast to add this episode to")]
    public Guid? PodcastId { get; set; }

    [Option('n', "podcast-name", Required = false, HelpText = "Name of the series to add this episode to, or to create")]
    public string? PodcastName { get; set; }

    [Option('a', "acknowledge-expensive-queries", Required = false, Default = false,
        HelpText = "Allow expensive queries")]
    public bool AllowExpensiveQueries { get; set; }

    [Option('m', "match-other-services", Required = false, Default = false, HelpText = "Match other services")]
    public bool MatchOtherServices { get; set; }

    [Option('d', "dry-run", Required = false, Default = false, HelpText = "Run matching but do not write the database or search index")]
    public bool DryRun { get; set; }

    [Option('i', "no-index", Default = false, HelpText = "Do not reindex search-index")]
    public bool NoIndex { get; set; }

    [Option('l', "is-internet-archive-playlist", Default = false,
        HelpText = "Url contains a playlist of internet-archive urls to submit")]
    public bool IsInternetArchivePlaylist { get; set; }

    [Option('c', "create-podcast", Default = false, HelpText = "Create new podcast")]
    public bool CreatePodcast { get; set; }

    [Option('s', "stage", Required = false, Default = false,
        HelpText = "Stage each url as a staged submission for review instead of persisting (needs submitStaging:Enabled)")]
    public bool Stage { get; set; }

    [Option('r', "refresh-meta", Required = false, Default = false,
        HelpText = "Overwrite title/description/release/length/image on an existing matched episode from freshly extracted meta")]
    public bool RefreshMeta { get; set; }
}
