using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using RedditPodcastPoster.Episodes.Matching;
using RedditPodcastPoster.Episodes.Merging;
using RedditPodcastPoster.Models.Catalogue;
using RedditPodcastPoster.Models.Episodes;
using RedditPodcastPoster.Models.Podcasts;
using RedditPodcastPoster.PodcastServices.Abstractions;
using RedditPodcastPoster.PodcastServices.Abstractions.Matching;
using RedditPodcastPoster.PodcastServices.Abstractions.Models;

namespace RedditPodcastPoster.PodcastServices.Merging;

/// <summary>
/// Merges incoming catalogue episodes into stored episodes. When more than one stored episode passes
/// <see cref="IEpisodePlatformMatcher"/>, <see cref="IEpisodeMergeCandidateScorer"/> may pick a clear winner;
/// otherwise the incoming episode is recorded as failed. A single certain match (platform id, exact title,
/// EpisodeMatchRegex) is never scored; a single heuristic match is scored and, below the minimum, treated as no match.
/// A republished-audio match (#1889) counts only when no stored episode matches by another rule.
/// Audio a usual release interval or more after a video-only episode is not that episode (#2107,
/// <see cref="UsualReleaseInterval"/>).
/// An upload that would otherwise be added is joined to a stored episode when two late-publication clues agree
/// (#2298, <see cref="LatePublicationCorpus"/>). That step is the index merge only, not <see cref="FindMatch"/>.
/// </summary>
public class EpisodeMerger(
    IEpisodePlatformMatcher platformMatcher,
    IEpisodePlatformMerger platformMerger,
    IEpisodeMergeCandidateScorer candidateScorer,
    ILogger<EpisodeMerger> logger) : IEpisodeMerger
{
    public EpisodeMergeResult MergeEpisodes(
        PodcastBase podcast,
        IEnumerable<Episode> existingEpisodes,
        IEnumerable<Episode> episodesToMerge) =>
        MergeEpisodes(podcast, existingEpisodes, episodesToMerge, []);

    public IReadOnlyList<Episode> FindLatePublicationSuspects(
        PodcastBase podcast,
        IEnumerable<Episode> existingEpisodes,
        IEnumerable<Episode> episodesToMerge)
    {
        if (podcast.CatalogueParentSameTitleMatching)
        {
            return [];
        }

        // A merge only takes candidates away, so no episode can join later that has no clue now.
        var corpus = new LatePublicationCorpus(podcast.Name, existingEpisodes);
        var episodeMatchRegex = EpisodeMatchRegexes.TryCreate(podcast.EpisodeMatchRegex);
        return episodesToMerge
            .Where(x => corpus.Decide(x, episodeMatchRegex).Outcome != LatePublicationOutcome.New)
            .ToList();
    }

    public EpisodeMergeResult MergeEpisodes(
        PodcastBase podcast,
        IEnumerable<Episode> existingEpisodes,
        IEnumerable<Episode> episodesToMerge,
        IReadOnlyCollection<Episode> notToJoinLate)
    {
        var episodeMatchRegex = EpisodeMatchRegexes.TryCreate(podcast.EpisodeMatchRegex);

        var existingList = existingEpisodes.ToList();
        var addedEpisodes = new List<Episode>();
        var mergedEpisodes = new List<(Episode Existing, Episode NewDetails)>();
        var failedEpisodes = new List<IEnumerable<Episode>>();
        var failedMerges = new List<FailedEpisodeMerge>();
        var episodesToSave = new List<Episode>();
        // Taken before anything is added, so this batch does not change what counts as usual.
        var usualIntervalDays = UsualReleaseInterval.Days(existingList);
        // #2298: read before anything is added, for the same reason. Not for TV shows and news organisations: only
        // podcasts were measured, and their pass holds a release window, not the whole show.
        var storedAtStart = existingList.ToList();
        var lateCorpus = new Lazy<LatePublicationCorpus>(() => new LatePublicationCorpus(podcast.Name, storedAtStart));

        foreach (var episodeToMerge in episodesToMerge)
        {
            var (existingEpisode, ambiguity) =
                Resolve(podcast, episodeToMerge, existingList, usualIntervalDays, episodeMatchRegex, logger);
            if (ambiguity != null)
            {
                failedEpisodes.Add(ambiguity.Candidates);
                failedMerges.Add(ToFailedMerge(episodeToMerge, ambiguity.Candidates, ambiguity.Decision));
                continue;
            }

            if (existingEpisode == null && !podcast.CatalogueParentSameTitleMatching &&
                !notToJoinLate.Contains(episodeToMerge, ReferenceEqualityComparer.Instance))
            {
                existingEpisode = JoinLatePublication(
                    podcast, episodeToMerge, lateCorpus.Value, episodeMatchRegex);
            }

            if (existingEpisode == null)
            {
                episodeToMerge.Id = Guid.NewGuid();
                CatalogueCreated.Stamp(episodeToMerge);
                episodeToMerge.SetPodcastProperties(podcast, inheritLanguageIfUnset: true);
                addedEpisodes.Add(episodeToMerge);
                episodesToSave.Add(episodeToMerge);
                existingList.Add(episodeToMerge);
                continue;
            }

            var updated = platformMerger.MergeInPlace(existingEpisode, episodeToMerge, podcast);
            existingEpisode.SetPodcastProperties(podcast);

            if (updated)
            {
                mergedEpisodes.Add((Existing: existingEpisode, NewDetails: episodeToMerge));
                episodesToSave.Add(existingEpisode);
            }
        }

        return new EpisodeMergeResult(episodesToSave, addedEpisodes, mergedEpisodes, failedEpisodes, failedMerges);
    }

    public EpisodeMatchLookup FindMatch(PodcastBase podcast, Episode incoming, IReadOnlyList<Episode> existingEpisodes)
    {
        // Silent: a preview merges and adds nothing, so it must not log that it did.
        var (match, ambiguity) = Resolve(
            podcast, incoming, existingEpisodes.ToList(), UsualReleaseInterval.Days(existingEpisodes),
            EpisodeMatchRegexes.TryCreate(podcast.EpisodeMatchRegex), NullLogger.Instance);
        return new EpisodeMatchLookup(match, ambiguity != null);
    }

    private (Episode? Match, Ambiguity? Ambiguity) Resolve(
        PodcastBase podcast,
        Episode episodeToMerge,
        List<Episode> existingList,
        int? usualIntervalDays,
        Regex? episodeMatchRegex,
        ILogger log)
    {
        var classified = existingList
            .Select(x => (Episode: x, Kind: platformMatcher.Classify(
                x,
                episodeToMerge,
                episodeMatchRegex,
                podcast,
                existingList)))
            .Where(x => x.Kind != EpisodeMatchKind.None)
            .ToList();
        // #1889: republished audio is a fallback, so it cannot make a match by another rule ambiguous.
        if (classified.Any(x => x.Kind != EpisodeMatchKind.RepublishedAudio))
        {
            classified.RemoveAll(x => x.Kind == EpisodeMatchKind.RepublishedAudio);
        }

        // #2107: after the fallback above, so refusing last week's video does not hand the audio to an older one.
        // Republished audio is its own rule (#1889) and keeps its own much longer gap.
        for (var i = classified.Count - 1; i >= 0; i--)
        {
            var (candidate, kind) = classified[i];
            if (kind == EpisodeMatchKind.RepublishedAudio ||
                !UsualReleaseInterval.IsLaterReleasesAudio(podcast, candidate, episodeToMerge, usualIntervalDays))
            {
                continue;
            }

            log.LogWarning(
                "Episode merge refused a later release's audio: podcast '{PodcastName}' ({PodcastId}) incoming '{IncomingTitle}' released {IncomingRelease:O} not merged into video-only '{CandidateTitle}' ({CandidateId}) released {CandidateRelease:O}; usual release interval {IntervalDays} days.",
                podcast.Name,
                podcast.Id,
                episodeToMerge.Title,
                episodeToMerge.ReleaseUtc,
                candidate.Title,
                candidate.Id,
                candidate.ReleaseUtc,
                usualIntervalDays);
            classified.RemoveAt(i);
        }

        var matchingExisting = classified.Select(x => x.Episode).ToList();

        Episode? existingEpisode;
        if (matchingExisting.Count == 0)
        {
            existingEpisode = null;
        }
        else if (matchingExisting.Count == 1)
        {
            existingEpisode = matchingExisting[0];
            if (classified[0].Kind != EpisodeMatchKind.Certain)
            {
                var single = candidateScorer.DecideSingleHeuristic(podcast, episodeToMerge, existingEpisode);
                if (!single.Accepted)
                {
                    log.LogWarning(
                        "Episode merge single heuristic match rejected: podcast '{PodcastName}' ({PodcastId}) incoming '{IncomingTitle}' not merged into '{CandidateTitle}' ({CandidateId}); score {Score} below minimum {MinScore}. Added as a new episode.",
                        podcast.Name,
                        podcast.Id,
                        episodeToMerge.Title,
                        existingEpisode.Title,
                        existingEpisode.Id,
                        single.Score,
                        single.MinScore);
                    existingEpisode = null;
                }
            }
        }
        else
        {
            var decision = candidateScorer.Decide(podcast, episodeToMerge, matchingExisting);
            if (decision.Winner == null)
            {
                return (null, new Ambiguity(matchingExisting, decision));
            }

            log.LogInformation(
                "Episode merge tie-broken: podcast '{PodcastName}' ({PodcastId}) incoming '{IncomingTitle}' merged into '{WinnerTitle}' ({WinnerId}). Candidate scores: {CandidateScores}.",
                podcast.Name,
                podcast.Id,
                episodeToMerge.Title,
                decision.Winner.Title,
                decision.Winner.Id,
                FormatScores(decision.Scores));
            existingEpisode = decision.Winner;
        }

        return (existingEpisode, null);
    }

    /// <summary>
    /// The stored episode <paramref name="incoming"/> is a late publication of, or null when it is to be added. A
    /// suspicion (<see cref="LatePublicationOutcome.HoldForPerson"/>) is only logged and added until RPP#2308.
    /// </summary>
    private Episode? JoinLatePublication(
        PodcastBase podcast,
        Episode incoming,
        LatePublicationCorpus corpus,
        Regex? episodeMatchRegex)
    {
        var decision = corpus.Decide(incoming, episodeMatchRegex);
        if (decision.Outcome == LatePublicationOutcome.HoldForPerson)
        {
            logger.LogInformation(
                "Episode merge suspects a late publication: podcast '{PodcastName}' ({PodcastId}) incoming '{IncomingTitle}' added as a new episode; candidates: {Candidates}.",
                podcast.Name,
                podcast.Id,
                incoming.Title,
                FormatClues(decision.Candidates));
        }

        if (decision.Target is not { } target)
        {
            return null;
        }

        // #1889 / #2107 still hold: a week whose video has not arrived does not attach to an earlier video.
        var sinceTarget = incoming.ReleaseUtc - target.ReleaseUtc;
        if (UsualReleaseInterval.IsAudioForStoredVideoOnly(target, incoming) &&
            sinceTarget > TimeSpan.Zero && sinceTarget <= RepublishedAudioMatch.MinReleaseGap)
        {
            logger.LogInformation(
                "Episode merge suspects a late publication: podcast '{PodcastName}' ({PodcastId}) incoming '{IncomingTitle}' added as a new episode, too soon after the video-only episode to join; candidates: {Candidates}.",
                podcast.Name,
                podcast.Id,
                incoming.Title,
                FormatClues(decision.Candidates));
            return null;
        }

        logger.LogInformation(
            "Episode merge joined a late publication: podcast '{PodcastName}' ({PodcastId}) incoming '{IncomingTitle}' merged into '{TargetTitle}' ({TargetId}); clues: {Candidates}.",
            podcast.Name,
            podcast.Id,
            incoming.Title,
            target.Title,
            target.Id,
            FormatClues(decision.Candidates));
        return target;
    }

    private static string FormatClues(IEnumerable<LatePublicationCandidate> candidates) =>
        string.Join("; ", candidates.Select(c => $"'{c.Episode.Title}' ({c.Episode.Id})={c.Clues}"));

    private sealed record Ambiguity(List<Episode> Candidates, EpisodeMergeTieBreakDecision Decision);

    private static FailedEpisodeMerge ToFailedMerge(
        Episode incoming,
        IReadOnlyList<Episode> candidates,
        EpisodeMergeTieBreakDecision decision)
    {
        return new FailedEpisodeMerge(
            incoming,
            candidates
                .Select(c => new FailedEpisodeMergeCandidate(
                    c,
                    decision.Scores.FirstOrDefault(s => ReferenceEquals(s.Candidate, c))?.Score))
                .ToList(),
            decision.Reason);
    }

    private static string FormatScores(IEnumerable<EpisodeMergeCandidateScore> scores) =>
        string.Join(", ", scores.Select(s => $"'{s.Candidate.Title}' ({s.Candidate.Id})={s.Score}"));
}
