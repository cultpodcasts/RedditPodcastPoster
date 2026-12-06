using System.Text.RegularExpressions;
using RedditPodcastPoster.Episodes.Matching;
using RedditPodcastPoster.Models.Episodes;
using RedditPodcastPoster.Models.Podcasts;
using EpisodeModel = RedditPodcastPoster.Models.Episodes.Episode;

namespace RedditPodcastPoster.PodcastServices.YouTube.Services;

/// <summary>
/// Removes YouTube candidates that cannot be the episode being enriched before any matching strategy runs (#1675):
/// a video whose title carries a different episode number, and a video another episode of the podcast already owns.
/// </summary>
public static class YouTubeEpisodeCandidateFilter
{
    /// <summary>
    /// Drops candidates whose title has a different episode number to <paramref name="episode"/>'s, per
    /// <see cref="EpisodeNumbers.Compare"/> with the podcast's <see cref="Podcast.EpisodeMatchRegex"/> (when set).
    /// </summary>
    public static IList<T> ExcludeConflictingEpisodeNumbers<T>(
        EpisodeModel episode,
        Podcast? podcast,
        IList<T> candidates,
        Func<T, string?> titleOf)
    {
        var regex = CreateRegex(podcast);
        var kept = candidates
            .Where(x => EpisodeNumbers.Compare(episode.Title, titleOf(x), regex) != EpisodeNumberVerdict.Different)
            .ToList();
        return kept.Count == candidates.Count ? candidates : kept;
    }

    /// <summary>
    /// Drops candidates whose video id is already the YouTube id of a different episode in
    /// <paramref name="podcastEpisodes"/>: one video is one episode.
    /// </summary>
    public static IList<T> ExcludeOwnedByOtherEpisodes<T>(
        EpisodeModel episode,
        IEnumerable<EpisodeModel> podcastEpisodes,
        IList<T> candidates,
        Func<T, string?> videoIdOf)
    {
        var owned = podcastEpisodes
            .Where(x => x.Id != episode.Id)
            .Select(EpisodeServicePresence.YouTubeEpisodeId)
            .Where(x => !string.IsNullOrWhiteSpace(x))
            .ToHashSet(StringComparer.Ordinal);
        if (owned.Count == 0)
        {
            return candidates;
        }

        var kept = candidates.Where(x => !owned.Contains(videoIdOf(x) ?? string.Empty)).ToList();
        return kept.Count == candidates.Count ? candidates : kept;
    }

    public static Regex? CreateRegex(Podcast? podcast)
    {
        try
        {
            return EpisodeMatchRegexes.Create(podcast?.EpisodeMatchRegex);
        }
        catch (ArgumentException)
        {
            // A stored pattern that no longer compiles must not stop enrichment; fall back to the title markers.
            return null;
        }
    }
}
