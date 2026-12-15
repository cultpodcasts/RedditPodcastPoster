using System.Globalization;
using System.Text;
using RedditPodcastPoster.Models.TvShows;
using RedditPodcastPoster.TheTvdb.Models;

namespace RedditPodcastPoster.Catalogue.TvShows;

/// <summary>
/// The pure matching and classification rules of the episode-list diff. No I/O. Rules and rationale:
/// docs/tv-episode-list-diff.md (RPP #1673 slice a).
/// </summary>
public static class TvShowEpisodeListDiffer
{
    /// <summary>The dedupe key an EpisodeList staged submission will claim for this episode (slice b).</summary>
    public static string ClaimKeyFor(long tvdbEpisodeId) =>
        string.Create(CultureInfo.InvariantCulture, $"tvdb:{tvdbEpisodeId}");

    public static TvShowEpisodeListDiffReport Diff(
        TvShow tvShow,
        IReadOnlyList<TheTvdbEpisode> upstream,
        IReadOnlyList<StoredTvEpisode> stored,
        TvShowEpisodeListDiffOptions options,
        DateOnly today)
    {
        var consumed = new HashSet<Guid>();
        var matched = new List<MatchedUpstreamEpisode>();
        var missing = new List<MissingUpstreamEpisode>();
        int notYetAired = 0, undated = 0, specialsSkipped = 0, alreadyStaged = 0;

        foreach (var episode in upstream)
        {
            if (TryMatch(episode, stored, consumed) is { } hit)
            {
                consumed.Add(hit.Row.Id);
                matched.Add(new MatchedUpstreamEpisode(
                    episode.Id, hit.Row.Id, hit.Kind, hit.Row.Removed || hit.Row.Ignored));
                continue;
            }

            var isSpecial = episode.SeasonNumber == 0;
            if (isSpecial && !options.IncludeSpecials)
            {
                specialsSkipped++;
            }
            else if (episode.AirDate is not { } airDate)
            {
                undated++;
            }
            else if (airDate > today)
            {
                notYetAired++;
            }
            else if (options.StagedClaimKeys.Contains(ClaimKeyFor(episode.Id)))
            {
                alreadyStaged++;
            }
            else
            {
                missing.Add(new MissingUpstreamEpisode(
                    episode.Id,
                    episode.SeasonNumber,
                    episode.EpisodeNumber,
                    episode.Name,
                    airDate,
                    episode.TmdbEpisodeId,
                    episode.ImdbTitleId,
                    isSpecial,
                    ClaimKeyFor(episode.Id)));
            }
        }

        return new TvShowEpisodeListDiffReport(
            tvShow.Id,
            tvShow.Name,
            tvShow.TvdbId,
            TvShowEpisodeListDiffStatus.Completed,
            Error: null,
            stored.Count,
            upstream.Count,
            matched,
            missing
                .OrderBy(m => m.SeasonNumber ?? int.MaxValue)
                .ThenBy(m => m.EpisodeNumber ?? int.MaxValue)
                .ThenBy(m => m.AirDate)
                .ToArray(),
            notYetAired,
            undated,
            specialsSkipped,
            alreadyStaged);
    }

    private static (StoredTvEpisode Row, TvEpisodeMatchKind Kind)? TryMatch(
        TheTvdbEpisode episode,
        IReadOnlyList<StoredTvEpisode> stored,
        HashSet<Guid> consumed)
    {
        var open = stored.Where(row => !consumed.Contains(row.Id)).ToArray();

        // Provider ids first, strongest first.
        if (open.FirstOrDefault(row => row.TvdbId == episode.Id) is { } byTvdb)
        {
            return (byTvdb, TvEpisodeMatchKind.TvdbId);
        }

        if (episode.TmdbEpisodeId is { } tmdbId &&
            open.FirstOrDefault(row => row.TmdbId == tmdbId) is { } byTmdb)
        {
            return (byTmdb, TvEpisodeMatchKind.TmdbId);
        }

        if (!string.IsNullOrWhiteSpace(episode.ImdbTitleId) &&
            open.FirstOrDefault(row => string.Equals(
                row.ImdbId, episode.ImdbTitleId, StringComparison.OrdinalIgnoreCase)) is { } byImdb)
        {
            return (byImdb, TvEpisodeMatchKind.ImdbId);
        }

        // Fallback keys apply only to rows whose TheTVDB identity is unresolved: a row that already carries another
        // TheTVDB id is a different episode.
        var unresolved = open.Where(row => row.TvdbId is null).ToArray();

        if (episode is { SeasonNumber: { } season, EpisodeNumber: { } number } &&
            unresolved.FirstOrDefault(row => row.SeasonNumber == season && row.EpisodeNumber == number) is
                { } byPosition)
        {
            return (byPosition, TvEpisodeMatchKind.SeasonAndEpisodeNumber);
        }

        // A title only ever counts when the air date corroborates it (within a day for timezone slip).
        if (episode.AirDate is { } airDate)
        {
            var title = NormaliseTitle(episode.Name);
            if (title.Length > 0 &&
                unresolved.FirstOrDefault(row =>
                    row.ReleaseDate is { } release &&
                    Math.Abs(release.DayNumber - airDate.DayNumber) <= 1 &&
                    NormaliseTitle(row.Title) == title) is { } byTitle)
            {
                return (byTitle, TvEpisodeMatchKind.TitleAndAirDate);
            }
        }

        return null;
    }

    private static string NormaliseTitle(string title)
    {
        var builder = new StringBuilder(title.Length);
        foreach (var c in title.Normalize(NormalizationForm.FormKC))
        {
            if (char.IsLetterOrDigit(c))
            {
                builder.Append(char.ToLowerInvariant(c));
            }
        }

        return builder.ToString();
    }
}
