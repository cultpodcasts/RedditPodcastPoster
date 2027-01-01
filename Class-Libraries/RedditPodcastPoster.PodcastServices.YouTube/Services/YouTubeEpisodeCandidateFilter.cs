using System.Text.RegularExpressions;
using RedditPodcastPoster.Episodes.Matching;
using RedditPodcastPoster.Models.Episodes;
using RedditPodcastPoster.Models.Podcasts;
using EpisodeModel = RedditPodcastPoster.Models.Episodes.Episode;

namespace RedditPodcastPoster.PodcastServices.YouTube.Services;

/// <summary>
/// Removes YouTube candidates that cannot be the episode being enriched before any matching strategy runs (#1675):
/// for a podcast with an <c>episodeMatchRegex</c>, a video whose title carries a different episode number; and a video
/// another episode of the podcast already owns.
/// </summary>
public static class YouTubeEpisodeCandidateFilter
{
    /// <summary>The podcast's compiled <see cref="Podcast.EpisodeMatchRegex"/>; null when it has none (no veto applies).</summary>
    public static Regex? CreateRegex(PodcastBase? podcast) => EpisodeMatchRegexes.TryCreate(podcast?.EpisodeMatchRegex);

    /// <summary>
    /// For a podcast with a regex, drops candidates whose title is <see cref="EpisodeNumberVerdict.Different"/> from
    /// <paramref name="episode"/>'s. Without a regex nothing is dropped: those podcasts keep their existing matching.
    /// </summary>
    public static IList<T> ExcludeConflictingEpisodeNumbers<T>(
        EpisodeModel episode,
        Regex? episodeMatchRegex,
        IList<T> candidates,
        Func<T, string?> titleOf)
    {
        if (episodeMatchRegex == null)
        {
            return candidates;
        }

        var kept = candidates
            .Where(x => EpisodeNumbers.Compare(episode.Title, titleOf(x), episodeMatchRegex) !=
                        EpisodeNumberVerdict.Different)
            .ToList();
        return kept.Count == candidates.Count ? candidates : kept;
    }

    /// <summary>
    /// Drops candidates whose video id is in <paramref name="ownedYouTubeIds"/> (the ids other episodes of the podcast carry).
    /// </summary>
    public static IList<T> ExcludeOwned<T>(
        IReadOnlySet<string> ownedYouTubeIds,
        IList<T> candidates,
        Func<T, string?> videoIdOf)
    {
        if (ownedYouTubeIds.Count == 0)
        {
            return candidates;
        }

        var kept = candidates.Where(x => !ownedYouTubeIds.Contains(videoIdOf(x) ?? string.Empty)).ToList();
        return kept.Count == candidates.Count ? candidates : kept;
    }

    /// <summary>The YouTube ids of every episode other than <paramref name="episode"/>.</summary>
    public static HashSet<string> OwnedByOtherEpisodes(
        EpisodeModel episode, IEnumerable<EpisodeModel> podcastEpisodes) =>
        podcastEpisodes
            .Where(x => x.Id != episode.Id)
            .Select(EpisodeServicePresence.YouTubeEpisodeId)
            .Where(x => !string.IsNullOrWhiteSpace(x))
            .Select(x => x!)
            .ToHashSet(StringComparer.Ordinal);
}
