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
        var matches = MatchTierByTier(upstream, stored);
        var matched = new List<MatchedUpstreamEpisode>();
        var missing = new List<MissingUpstreamEpisode>();
        int notYetAired = 0, undated = 0, specialsSkipped = 0, alreadyStaged = 0;

        for (var index = 0; index < upstream.Count; index++)
        {
            var episode = upstream[index];
            if (matches.TryGetValue(index, out var hit))
            {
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

    /// <summary>
    /// Runs each tier across the whole upstream list before the next, so a weak title match on one episode can never
    /// consume a stored row that another episode matches by id. Rows are consumed as they match.
    /// </summary>
    private static Dictionary<int, (StoredTvEpisode Row, TvEpisodeMatchKind Kind)> MatchTierByTier(
        IReadOnlyList<TheTvdbEpisode> upstream,
        IReadOnlyList<StoredTvEpisode> stored)
    {
        var matches = new Dictionary<int, (StoredTvEpisode Row, TvEpisodeMatchKind Kind)>();
        var consumed = new HashSet<Guid>();

        void Pass(TvEpisodeMatchKind kind, Func<TheTvdbEpisode, IEnumerable<StoredTvEpisode>> candidates)
        {
            for (var index = 0; index < upstream.Count; index++)
            {
                if (matches.ContainsKey(index))
                {
                    continue;
                }

                var row = candidates(upstream[index]).FirstOrDefault(r => !consumed.Contains(r.Id));
                if (row is null)
                {
                    continue;
                }

                consumed.Add(row.Id);
                matches[index] = (row, kind);
            }
        }

        // A row carrying another TheTVDB id is a different episode, so only rows with no TheTVDB id (or this one)
        // can match on the other keys.
        bool CouldBe(StoredTvEpisode row, TheTvdbEpisode episode) => row.TvdbId is null || row.TvdbId == episode.Id;

        Pass(TvEpisodeMatchKind.TvdbId, e => stored.Where(r => r.TvdbId == e.Id));
        Pass(TvEpisodeMatchKind.TmdbId,
            e => e.TmdbEpisodeId is { } id
                ? stored.Where(r => r.TmdbId == id && CouldBe(r, e))
                : []);
        Pass(TvEpisodeMatchKind.ImdbId,
            e => string.IsNullOrWhiteSpace(e.ImdbTitleId)
                ? []
                : stored.Where(r => string.Equals(r.ImdbId, e.ImdbTitleId, StringComparison.OrdinalIgnoreCase) &&
                                    CouldBe(r, e)));
        Pass(TvEpisodeMatchKind.SeasonAndEpisodeNumber,
            e => e is { SeasonNumber: { } season, EpisodeNumber: { } number }
                ? stored.Where(r => r.TvdbId is null && r.SeasonNumber == season && r.EpisodeNumber == number)
                : []);

        // A title only ever counts when the air date corroborates it (within a day for timezone slip); the nearest
        // release wins.
        Pass(TvEpisodeMatchKind.TitleAndAirDate, e =>
        {
            if (e.AirDate is not { } airDate)
            {
                return [];
            }

            var title = NormaliseTitle(e.Name);
            if (title.Length == 0)
            {
                return [];
            }

            return stored
                .Where(r => r.TvdbId is null && r.ReleaseDate is { } release &&
                            Math.Abs(release.DayNumber - airDate.DayNumber) <= 1 &&
                            NormaliseTitle(r.Title) == title)
                .OrderBy(r => Math.Abs(r.ReleaseDate!.Value.DayNumber - airDate.DayNumber));
        });

        return matches;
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
