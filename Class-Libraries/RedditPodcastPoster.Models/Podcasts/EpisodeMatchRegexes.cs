using System.Collections.Concurrent;
using System.Text.RegularExpressions;

namespace RedditPodcastPoster.Models.Podcasts;

/// <summary>
/// The one place a podcast's <see cref="Podcast.EpisodeMatchRegex"/> is compiled and validated.
/// <para>
/// The pattern pairs an episode title with the same episode on another platform. It needs a named group:
/// <c>episodematch</c> (the episode number or id; two titles pair when it is equal and conflict when it
/// differs) or <c>title</c> (the part of the title that is the same on both platforms). A pattern with neither
/// group never extracts anything, so it silently does nothing.
/// </para>
/// </summary>
public static class EpisodeMatchRegexes
{
    public const string EpisodeMatchGroup = "episodematch";
    public const string TitleGroup = "title";

    // Patterns are per podcast and few; a compiled Regex is thread-safe, so each distinct pattern is built once.
    private static readonly ConcurrentDictionary<string, Regex?> Cache = new(StringComparer.Ordinal);

    /// <summary>
    /// The one place a stored pattern becomes a <see cref="Regex"/>: built with <see cref="Podcast.EpisodeMatchFlags"/> and
    /// <see cref="DescriptionRegexTokens.MatchTimeout"/> so a pathological pattern cannot hang an indexer run, and
    /// built once per distinct pattern. Null when there is no pattern or it does not compile (callers that need the
    /// reason use <see cref="TryValidate"/>).
    /// </summary>
    public static Regex? TryCreate(string? pattern)
    {
        if (string.IsNullOrWhiteSpace(pattern))
        {
            return null;
        }

        return Cache.GetOrAdd(pattern, static p => Build(p, out _));
    }

    private static Regex? Build(string pattern, out string? error)
    {
        try
        {
            error = null;
            return new Regex(pattern, Podcast.EpisodeMatchFlags, DescriptionRegexTokens.MatchTimeout);
        }
        catch (ArgumentException ex)
        {
            error = ex.Message;
            return null;
        }
    }

    /// <summary>
    /// True when <paramref name="pattern"/> is empty (clears the regex) or compiles and has an
    /// <see cref="EpisodeMatchGroup"/> or <see cref="TitleGroup"/> group. Otherwise <paramref name="error"/>
    /// says what is wrong.
    /// </summary>
    public static bool TryValidate(string? pattern, out string? error)
    {
        error = null;
        if (string.IsNullOrWhiteSpace(pattern))
        {
            return true;
        }

        var regex = Build(pattern, out var buildError);
        if (regex == null)
        {
            error = $"The pattern is not a valid regular expression: {buildError}";
            return false;
        }

        var groupNames = regex.GetGroupNames();
        if (!groupNames.Contains(EpisodeMatchGroup) && !groupNames.Contains(TitleGroup))
        {
            error =
                $"The pattern has no named group '{EpisodeMatchGroup}' or '{TitleGroup}', so it can never match an episode. " +
                $"Capture the episode number as (?'{EpisodeMatchGroup}'\\d+).";
            return false;
        }

        return true;
    }
}
