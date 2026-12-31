using System.Numerics;
using System.Text.RegularExpressions;
using RedditPodcastPoster.Episodes.Extensions;
using RedditPodcastPoster.Models.Episodes;

namespace RedditPodcastPoster.Episodes.Matching;

/// <summary>
/// #2298 (Jon, 31 Dec 2026): the one definition of when an upload published long after its episode (a YouTube video
/// after the audio, or audio after the video) belongs to that episode. No release date is read. Four strong clues,
/// each counted only when exactly one stored episode of the show has it: length within 10 seconds, episode number,
/// title, and the opening of the description. Two on one episode join; fewer is for a person (RPP#2308) or, with
/// none, a new episode. An episode whose length differs by more than the greater of 5 minutes and 10%, or whose
/// season, episode or part number differs, is never a candidate. Built once per show from its stored episodes, so
/// text the show repeats (series tags, sponsor reads) is not evidence.
/// </summary>
public sealed class LatePublicationCorpus
{
    public static readonly TimeSpan LengthClue = TimeSpan.FromSeconds(10);
    public static readonly TimeSpan LengthVetoFloor = TimeSpan.FromMinutes(5);
    public const double LengthVetoFraction = 0.1;

    /// <summary>A title segment or description sentence in this many stored episodes is the show's boilerplate.</summary>
    private const int RepeatedIn = 3;

    private const int MinSentenceSpaces = 7;
    private const int OpeningSentences = 3;
    private const int PrefixWords = 12;

    private readonly string _showName;
    private readonly HashSet<string> _repeatedSegments;
    private readonly HashSet<string> _repeatedSentences;
    private readonly List<Features> _stored;

    public LatePublicationCorpus(string? showName, IEnumerable<Episode> storedEpisodes)
    {
        var stored = storedEpisodes.ToList();
        _showName = LatePublicationText.Normalise(showName ?? string.Empty);
        _repeatedSegments = Repeated(stored.Select(x =>
            LatePublicationText.Segments(LatePublicationText.Markers(x.Title ?? string.Empty).Remainder)));
        _repeatedSentences = Repeated(stored.Select(x => LatePublicationText.Sentences(x.Description)));
        _stored = stored.Select(Read).ToList();
    }

    public LatePublicationDecision Decide(Episode incoming, Regex? episodeMatchRegex)
    {
        var bringsVideo = incoming.HasYouTubeIdentity();
        var bringsAudio = incoming.HasSpotifyIdentity() || incoming.HasAppleIdentity();
        if (!bringsVideo && !bringsAudio)
        {
            return LatePublicationDecision.New;
        }

        var upload = Read(incoming);
        var others = _stored.Where(x => !ReferenceEquals(x.Episode, incoming)).ToList();
        var lengths = others.Where(x => LengthsAgree(upload.Episode, x.Episode)).ToList();
        var numbers = others.Where(x => NumbersAgree(upload, x)).ToList();
        var titles = others.Where(x => TitlesAgree(upload, x)).ToList();
        var openings = others.Where(x => OpeningsAgree(upload, x)).ToList();

        var candidates = others
            .Where(x => Lacks(x.Episode, bringsVideo, bringsAudio) && !Vetoed(upload, x, episodeMatchRegex))
            .Select(x => new LatePublicationCandidate(x.Episode,
                Clue(lengths, x, LatePublicationClues.Length) |
                Clue(numbers, x, LatePublicationClues.Number) |
                Clue(titles, x, LatePublicationClues.Title) |
                Clue(openings, x, LatePublicationClues.Opening)))
            .Where(x => x.Clues != LatePublicationClues.None)
            .OrderByDescending(x => Count(x.Clues))
            .ToList();

        if (candidates.Count == 0)
        {
            return LatePublicationDecision.New;
        }

        var best = Count(candidates[0].Clues);
        return best >= 2 && (candidates.Count == 1 || Count(candidates[1].Clues) < best)
            ? new LatePublicationDecision(LatePublicationOutcome.Join, candidates[0].Episode, candidates)
            : new LatePublicationDecision(LatePublicationOutcome.HoldForPerson, null, candidates);
    }

    private static int Count(LatePublicationClues clues) => BitOperations.PopCount((uint)clues);

    private static LatePublicationClues Clue(
        List<Features> agreeing,
        Features candidate,
        LatePublicationClues clue) =>
        agreeing.Count == 1 && ReferenceEquals(agreeing[0], candidate) ? clue : LatePublicationClues.None;

    /// <summary>A late upload adds a platform group (video, or Spotify / Apple audio) the episode has none of.</summary>
    private static bool Lacks(Episode stored, bool video, bool audio) =>
        !(video && stored.HasYouTubeIdentity()) &&
        !(audio && (stored.HasSpotifyIdentity() || stored.HasAppleIdentity()));

    private static bool Vetoed(Features upload, Features stored, Regex? episodeMatchRegex)
    {
        var left = upload.Episode.Length;
        var right = stored.Episode.Length;
        if (left > TimeSpan.Zero && right > TimeSpan.Zero)
        {
            var proportional = (left > right ? left : right) * LengthVetoFraction;
            var allowed = proportional > LengthVetoFloor ? proportional : LengthVetoFloor;
            if ((left - right).Duration() > allowed)
            {
                return true;
            }
        }

        return Differ(upload.Numbers, stored.Numbers) ||
               Differ(upload.Seasons, stored.Seasons) ||
               Differ(upload.Parts, stored.Parts) ||
               EpisodeNumbers.Conflict(
                   upload.Episode.Title ?? string.Empty, stored.Episode.Title ?? string.Empty, episodeMatchRegex);
    }

    private static bool Differ(HashSet<int> left, HashSet<int> right) =>
        left.Count > 0 && right.Count > 0 && !left.Overlaps(right);

    private static bool LengthsAgree(Episode left, Episode right) =>
        left.Length > TimeSpan.Zero && right.Length > TimeSpan.Zero &&
        (left.Length - right.Length).Duration() <= LengthClue;

    private static bool NumbersAgree(Features left, Features right) =>
        left.Numbers.Overlaps(right.Numbers) && !Differ(left.Seasons, right.Seasons);

    /// <summary>Word overlap of 0.6 or more, or 80% of the shorter title's words (three or more).</summary>
    private static bool TitlesAgree(Features left, Features right)
    {
        var shared = left.Title.Count(right.Title.Contains);
        if (shared == 0)
        {
            return false;
        }

        var shorter = Math.Min(left.Title.Count, right.Title.Count);
        var longer = Math.Max(left.Title.Count, right.Title.Count);
        return shared == longer ||
               2.0 * shared / (shorter + longer) >= 0.6 ||
               (shorter >= 3 && shared >= 0.8 * shorter);
    }

    /// <summary>One of the first three sentences is identical, or the first twelve words are.</summary>
    private static bool OpeningsAgree(Features left, Features right) =>
        (left.Prefix.Length > 0 && left.Prefix == right.Prefix) ||
        left.Opening.Any(right.Opening.Contains);

    private Features Read(Episode episode)
    {
        var (seasons, numbers, parts, remainder) = LatePublicationText.Markers(episode.Title ?? string.Empty);
        var title = LatePublicationText.Segments(remainder)
            .Where(s => !_repeatedSegments.Contains(s))
            .Select(s => _showName.Length > 0 ? $" {s} ".Replace($" {_showName} ", " ").Trim() : s)
            .SelectMany(LatePublicationText.ContentWords)
            .ToHashSet();
        var sentences = LatePublicationText.Sentences(episode.Description)
            .Where(s => !_repeatedSentences.Contains(s))
            .ToList();
        var words = string.Join(' ', sentences).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return new Features(
            episode,
            seasons,
            numbers,
            parts,
            title,
            sentences.Where(s => s.Count(c => c == ' ') >= MinSentenceSpaces).Take(OpeningSentences).ToList(),
            words.Length < PrefixWords ? string.Empty : string.Join(' ', words.Take(PrefixWords)));
    }

    private static HashSet<string> Repeated(IEnumerable<IEnumerable<string>> perEpisode) =>
        perEpisode
            .SelectMany(x => x.Distinct())
            .GroupBy(x => x)
            .Where(x => x.Count() >= RepeatedIn)
            .Select(x => x.Key)
            .ToHashSet();

    private sealed record Features(
        Episode Episode,
        HashSet<int> Seasons,
        HashSet<int> Numbers,
        HashSet<int> Parts,
        HashSet<string> Title,
        List<string> Opening,
        string Prefix);
}
