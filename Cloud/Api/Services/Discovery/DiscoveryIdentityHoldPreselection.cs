using System.Text.RegularExpressions;
using RedditPodcastPoster.Models.Discovery;
using RedditPodcastPoster.Models.Podcasts;

namespace Api.Services.Discovery;

/// <summary>
/// Which candidate a discovery identity hold selects by default (#1703). By the time a hold exists no candidate's
/// playlist contains the video, so the playlist cannot decide; the result's own signals can, and only when exactly one
/// candidate fits: the result's matching podcast ids first, then the candidates' episode-include title regexes.
/// </summary>
public static class DiscoveryIdentityHoldPreselection
{
    private static readonly TimeSpan MatchTimeout = TimeSpan.FromSeconds(2);

    public static Guid? Choose(IReadOnlyList<Podcast> candidates, DiscoveryResult result)
    {
        var matching = candidates.Where(x => result.MatchingPodcastIds.Contains(x.Id)).ToArray();
        if (matching.Length == 1)
        {
            return matching[0].Id;
        }

        var title = result.EpisodeName;
        if (string.IsNullOrWhiteSpace(title))
        {
            return null;
        }

        var titled = candidates.Where(x => IncludesTitle(x, title)).ToArray();
        return titled.Length == 1 ? titled[0].Id : null;
    }

    private static bool IncludesTitle(Podcast podcast, string title)
    {
        if (string.IsNullOrWhiteSpace(podcast.EpisodeIncludeTitleRegex))
        {
            return false;
        }

        try
        {
            return Regex.IsMatch(
                title, podcast.EpisodeIncludeTitleRegex,
                Podcast.EpisodeIncludeTitleFlags & ~RegexOptions.Compiled, MatchTimeout);
        }
        catch (Exception ex) when (ex is ArgumentException or RegexMatchTimeoutException)
        {
            // A malformed or runaway curator pattern is not a signal.
            return false;
        }
    }
}
