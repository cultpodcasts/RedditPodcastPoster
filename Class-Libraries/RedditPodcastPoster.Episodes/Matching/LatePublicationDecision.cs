using RedditPodcastPoster.Models.Episodes;

namespace RedditPodcastPoster.Episodes.Matching;

/// <summary>The strong clues that an upload is a late publication of a stored episode (#2298).</summary>
[Flags]
public enum LatePublicationClues
{
    None = 0,

    /// <summary>Lengths within <see cref="LatePublicationCorpus.LengthClue"/>, and no other episode of the show is that close.</summary>
    Length = 1,

    /// <summary>The same episode number, carried by no other episode of the show.</summary>
    Number = 2,

    /// <summary>Titles agree, and no other episode's title does.</summary>
    Title = 4,

    /// <summary>The descriptions open alike, and no other episode's does.</summary>
    Opening = 8
}

public enum LatePublicationOutcome
{
    /// <summary>No clue: add the upload as a new episode.</summary>
    New = 0,

    /// <summary>
    /// Clues point at stored episodes but not two at one of them: a person should decide (RPP#2308). Until then the
    /// upload is added as a new episode.
    /// </summary>
    HoldForPerson = 1,

    /// <summary>Two or more clues agree on one stored episode: enrich it.</summary>
    Join = 2
}

public sealed record LatePublicationCandidate(Episode Episode, LatePublicationClues Clues);

/// <param name="Target">The episode to enrich; set only for <see cref="LatePublicationOutcome.Join"/>.</param>
/// <param name="Candidates">Every stored episode with a clue, for a person to choose from.</param>
public sealed record LatePublicationDecision(
    LatePublicationOutcome Outcome,
    Episode? Target,
    IReadOnlyList<LatePublicationCandidate> Candidates)
{
    public static readonly LatePublicationDecision New = new(LatePublicationOutcome.New, null, []);
}
