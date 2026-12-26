using System.Text.RegularExpressions;
using RedditPodcastPoster.Models.Films;

namespace RedditPodcastPoster.UrlSubmission.Services;

/// <summary>What the curator is looking for a film for: the episode's own details.</summary>
public sealed record FilmSearchSubject(
    string Title,
    string Description,
    IReadOnlyCollection<string> Subjects,
    TimeSpan Length,
    int? ReleaseYear);

public enum FilmCandidateStrength
{
    /// <summary>Shares something with the search, but not enough to read as the same film.</summary>
    Weak,

    /// <summary>The same title, or every word of a longer title, and nothing that says otherwise.</summary>
    Strong,

    /// <summary>The curator pasted this film's id, IMDb id or TMDB id.</summary>
    Id
}

public sealed record FilmCandidate(Film Film, FilmCandidateStrength Strength, double Score);

/// <summary>
/// #2058: ranks existing films for one episode. A search, not a suggestion: nothing is attached, and a one-word
/// film may appear. A word counts for less the more films use it, so everyday and topic words decide little and the
/// runtime, subjects and year order what is left.
/// </summary>
public static partial class FilmCandidateRanker
{
    private static readonly HashSet<string> StopWords = new(StringComparer.Ordinal)
    {
        "a", "an", "and", "are", "at", "be", "by", "for", "from", "how", "in", "is", "it", "my", "of", "on", "or",
        "s", "the", "to", "with"
    };

    private sealed record Indexed(Film Film, IReadOnlyList<HashSet<string>> Titles, HashSet<string> Description);

    /// <summary>Every matching film, best first. Removed films are never offered.</summary>
    /// <param name="subject">The episode.</param>
    /// <param name="query">Text or an id the curator typed; blank searches with the episode's title.</param>
    /// <param name="films">The film catalogue.</param>
    public static IReadOnlyList<FilmCandidate> Rank(
        FilmSearchSubject subject,
        string? query,
        IEnumerable<Film> films)
    {
        ArgumentNullException.ThrowIfNull(subject);
        ArgumentNullException.ThrowIfNull(films);

        var typed = query?.Trim();
        var fromEpisode = string.IsNullOrEmpty(typed);
        var text = fromEpisode ? subject.Title : typed!;
        var live = films.Where(x => !x.IsRemoved()).ToList();

        var id = fromEpisode ? null : PastedId.Parse(typed!);
        if (id is { OnlyAnId: true })
        {
            return live.Where(id.Matches).Select(x => new FilmCandidate(x, FilmCandidateStrength.Id, 0)).ToList();
        }

        var indexed = live
            .Select(x => new Indexed(
                x,
                new[] { x.Name }.Concat(x.AlternativeTitles ?? []).Select(Words).Where(w => w.Count > 0).ToList(),
                Words(x.Description)))
            .ToList();
        var uses = indexed
            .SelectMany(x => x.Titles.SelectMany(w => w).Concat(x.Description).Distinct())
            .GroupBy(x => x, StringComparer.Ordinal)
            .ToDictionary(x => x.Key, x => x.Count(), StringComparer.Ordinal);
        double Weight(string word) => Math.Log(1 + (double)indexed.Count / Math.Max(1, uses.GetValueOrDefault(word)));

        var folded = DiscoveryKindSuggester.FoldTitle(DiscoveryKindSuggester.TitleQuery(text));
        var queryWords = Words(DiscoveryKindSuggester.TitleQuery(text));
        var queryWeight = queryWords.Sum(Weight);
        var episodeDescription = Words(subject.Description);
        var subjects = subject.Subjects.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var writtenYear = DiscoveryKindSuggester.TrailingYear(text.Trim());
        var rare = Math.Max(2, indexed.Count / 20);

        var candidates = new List<FilmCandidate>();
        foreach (var (film, titles, description) in indexed)
        {
            var exact = new[] { film.Name }.Concat(film.AlternativeTitles ?? []).Any(t =>
                folded.Length > 0 &&
                DiscoveryKindSuggester.FoldTitle(DiscoveryKindSuggester.TitleQuery(t)) == folded);

            var titleScore = 0d;
            var wholeTitle = false;
            foreach (var title in titles)
            {
                var shared = title.Where(queryWords.Contains).ToList();
                if (shared.Count == 0)
                {
                    continue;
                }

                var sharedWeight = shared.Sum(Weight);
                var score = 50 * (sharedWeight / queryWeight) + 30 * (sharedWeight / title.Sum(Weight));
                titleScore = Math.Max(titleScore, score);
                wholeTitle |= shared.Count == title.Count && title.Count > 1;
            }

            var sharedDescription = episodeDescription
                .Where(w => description.Contains(w) && uses.GetValueOrDefault(w) <= rare)
                .Count();
            // A typed search also finds a film by its description; the episode's own title only does so when the
            // two descriptions share words that few films use.
            var byDescription = fromEpisode
                ? sharedDescription >= 2
                : queryWords.Count > 0 && queryWords.IsSubsetOf(description);
            var byId = id?.Matches(film) == true;
            if (!exact && titleScore <= 0 && !byDescription && !byId)
            {
                continue;
            }

            var bothLengths = subject.Length > TimeSpan.Zero && film.Length > TimeSpan.Zero;
            var durationAgrees = bothLengths && DiscoveryKindSuggester.DurationAgrees(subject.Length, film.Length);
            var durationDiffers = bothLengths && !durationAgrees;
            int? filmYear = film.Release is null ? null : film.Release.ToSortUtc().Year;
            var yearConflicts = filmYear is { } year &&
                                ((writtenYear is { } written && written != year) || subject.ReleaseYear < year);

            var total = titleScore
                        + (exact ? 100 : 0)
                        + (durationAgrees ? 30 : 0)
                        - (durationDiffers
                            ? 30 * Math.Abs((subject.Length - film.Length).TotalSeconds) /
                              Math.Max(subject.Length.TotalSeconds, film.Length.TotalSeconds)
                            : 0)
                        + Math.Min(15, 5 * film.Subjects.Count(subjects.Contains))
                        + Math.Min(10, 2 * sharedDescription)
                        + (writtenYear is not null && writtenYear == filmYear ? 20 : 0)
                        - (yearConflicts ? 20 : 0);

            var strength = byId
                ? FilmCandidateStrength.Id
                : !durationDiffers && !yearConflicts && (exact || (wholeTitle && durationAgrees))
                    ? FilmCandidateStrength.Strong
                    : FilmCandidateStrength.Weak;
            candidates.Add(new FilmCandidate(film, strength, total));
        }

        return candidates
            .OrderByDescending(x => x.Strength == FilmCandidateStrength.Id)
            .ThenByDescending(x => x.Score)
            .ThenBy(x => x.Film.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(x => x.Film.Id)
            .ToList();
    }

    private static HashSet<string> Words(string? text) =>
        DiscoveryKindSuggester.FoldTitle(text)
            .Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Where(x => !StopWords.Contains(x))
            .ToHashSet(StringComparer.Ordinal);

    /// <summary>A film id, IMDb id or TMDB id, alone or inside its page address.</summary>
    private sealed partial record PastedId(Guid? FilmId, string? ImdbId, int? TmdbId, bool OnlyAnId)
    {
        public bool Matches(Film film) =>
            film.Id == FilmId ||
            (ImdbId is not null && string.Equals(film.ImdbId, ImdbId, StringComparison.OrdinalIgnoreCase)) ||
            (TmdbId is not null && film.TmdbId == TmdbId);

        public static PastedId? Parse(string text)
        {
            if (Guid.TryParse(text, out var filmId))
            {
                return new PastedId(filmId, null, null, true);
            }

            var imdb = ImdbPattern().Match(text);
            if (imdb.Success)
            {
                return new PastedId(null, imdb.Value, null, true);
            }

            var page = TmdbPagePattern().Match(text);
            if (page.Success && int.TryParse(page.Groups[1].Value, out var fromPage))
            {
                return new PastedId(null, null, fromPage, true);
            }

            // A bare number may be a TMDB id or a title ("1984"), so it is searched as both.
            return text.All(char.IsAsciiDigit) && int.TryParse(text, out var number)
                ? new PastedId(null, null, number, false)
                : null;
        }

        [GeneratedRegex(@"\btt\d{7,}\b", RegexOptions.IgnoreCase)]
        private static partial Regex ImdbPattern();

        [GeneratedRegex(@"themoviedb\.org/movie/(\d+)", RegexOptions.IgnoreCase)]
        private static partial Regex TmdbPagePattern();
    }
}
