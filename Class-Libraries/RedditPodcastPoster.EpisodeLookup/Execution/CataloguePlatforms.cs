using RedditPodcastPoster.Episodes.Matching;
using RedditPodcastPoster.Episodes.Matching.Candidates;
using RedditPodcastPoster.Models.Podcasts;

namespace RedditPodcastPoster.EpisodeLookup;

/// <summary>Platform names used by catalogue sources, logs and <see cref="ICatalogueShowEpisodeCounts"/>.</summary>
public static class CataloguePlatforms
{
    public const string Spotify = "Spotify";
    public const string Apple = "Apple";

    /// <summary>
    /// Maps a catalogue source platform name to <see cref="Service"/> for miss-memory rows (#1558).
    /// </summary>
    public static Service ToService(string platform) => platform switch
    {
        Spotify => Service.Spotify,
        Apple => Service.Apple,
        "YouTube" => Service.YouTube,
        _ => throw new ArgumentOutOfRangeException(
            nameof(platform),
            platform,
            "Expected Spotify, Apple, or YouTube.")
    };
}
