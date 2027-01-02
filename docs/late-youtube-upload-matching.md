# Late YouTube upload matching (#1806)

A channel sometimes uploads the video of an audio episode weeks or months after the audio was indexed. The YouTube
publish time is then far outside every release window the matchers use, so the video was added as a second,
YouTube-only episode instead of enriching the stored audio episode.

Incident: The Cult on the Cape episode 44. Audio (Spotify and Apple) released 2026-09-22T10:00:00Z, 00:32:37, title
`Episode 44 Stories from the Stand`. Video published 2026-12-13T21:03:17Z (82 days later), 00:32:38, title
`The Cult on the Cape | Episode 44 - Stories from the Stand`. Podcast language null, no episode-match regex decision.

## Why the existing rules cannot match it

| Rule | Window | Result for 82 days |
|---|---|---|
| `ExactReleaseMatchStrategy`, zero publishing delay | `\|gap\| < 14 days` (`YouTubeAuthorityToAudioReleaseConsiderationThreshold`) | no |
| `ExactReleaseMatchStrategy`, delay configured | YouTube within 1 day of audio + delay | no |
| `EpisodeHelper.IsMatchingEpisode` title-only | fuzzy title at 95 | no (the ` - ` and the podcast-name prefix) |
| `EpisodeHelper.IsMatchingEpisode` cross-platform | same release window, same calendar day or delay-aligned | no |

## The rule

`LateYouTubeUploadMatch.IsSameEpisode` (in `RedditPodcastPoster.Episodes/Matching`) is the one definition. A YouTube
video enriches a stored audio episode that has no YouTube id, whatever the release gap, when all of these hold:

1. No episode-match regex decision applies. In the indexer matcher the regex branch returns before this rule when it
   extracts a number (or a `title` group) from both titles. A regex that is silent on these titles does not block it.
2. Both titles carry the same `Episode N` marker (`EpisodeTitlePartMarkers.SameEpisodeNumber`: `ep` / `episode`,
   same number set, and no part or trailing `(N)` marker differs). A missing marker on either side is never "same",
   with one exception (#2202): a title with no marker that starts with a bare number and a space
   (`02 The Unbreakable Cult | The recruiter`) takes it as its number when it is the other title's only episode
   number (`... Episode Two ...`). The number is removed from that title's stem. This applies to this rule only.
3. The titles have a non-empty, equal (or fuzzy score of at least 70) stem once the podcast name and the marker are
   removed and punctuation is collapsed (`LateYouTubeUploadMatch.Stem`).
4. Both lengths are known and differ by less than `EpisodeDurationTolerance.TitleSupportedYouTubeAudio` (the greater of
   5 minutes and 12% of the longer length).

Negative guards, each with a business-rules test: a different number, a different part, a different stem, a duration
outside the band, a stored episode that already holds a different YouTube id (`Classify` returns `None` before the
title rules), and an ambiguous pair (two stored candidates go to the existing tie-break and are never both enriched).

```mermaid
flowchart TD
    A[Incoming YouTube video, stored audio episode lacks YouTube] --> B{Platform ids decide?}
    B -- yes --> Z[Certain / None as before]
    B -- no --> C{Episode-match regex extracts both numbers?}
    C -- yes --> Z
    C -- no --> D[Exact title / fuzzy title + release / release + duration as before]
    D -- no match --> E{LateYouTubeUploadMatch}
    E -- same Episode N, same stem, duration in band --> F[Heuristic]
    E -- otherwise --> G[None: added as new]
    F --> H{EpisodeMergeCandidateScorer single heuristic score at least 36?}
    H -- yes --> I[Enrich stored episode]
    H -- no --> G
```

## Where it applies

| Path | Applies | Why |
|---|---|---|
| Indexer / `EpisodeMerger` (`PodcastUpdater`, Api hub and backlog index, Index CLI, `CatalogueParentsUpdater`) | yes | `EpisodePlatformMatcher.MatchesByDefaultHeuristics`, incoming YouTube only. Result `Heuristic`, so the merge scorer (`SingleHeuristicMinScore` 36) still rejects a weak pair |
| URL submit, discovery accept, staged commit `AttachUrl` (`EpisodeHelper.IsMatchingEpisode`) | yes, YouTube authority only | a submitted YouTube URL is explicit curator intent for an episode; the same evidence is still required |
| Spotify / Apple / BBC enrichers, `CatalogueEpisodeMatcher`, `FindCatalogueMatchByLength` | no | audio arriving after a YouTube-first row is the reverse direction and is not part of #1806 |
| YouTube finders (`PlaylistItemFinder`, `YouTubeSearchResultFinder`) | no change | they only see stored episodes inside the index window; the number logic there is unchanged |
| `ConflictingServiceKeys` / `ServiceLinkConflictGate` | no change | gated on Spotify or Apple authority; the rule only runs for YouTube authority |

## Limits

The merge scorer guards this rule. A pair whose duration gap is near the 5 minute window scores below 36
(duration credit falls to zero, release credit is zero for a gap over 30 days) unless description or subjects agree,
and is then added as a new episode unless two clues agree (below, #2298). That is deliberate: a number plus a wide duration band must not
attach a compilation. Episodes already duplicated need the data repair (`docs/merge-duplicate-episodes.md`); this
rule only stops new duplicates.

Log prefixes are unchanged: `Episode merge single heuristic match rejected:` and `Episode merge tie-broken:` in
`EpisodeMerger`, and `Service-link conflict candidate` in `EpisodeHelper`. App Insights keys off them.

## Two clues for any late upload (#2298)

Jon, 31 Dec 2026, from the replay on #2301. Definition: `LatePublicationCorpus` (`RedditPodcastPoster.Episodes/Matching`).
It covers a video published long after the audio and audio published long after the video. No release date is read.
The index merge asks it only for an upload that the rules above would add as new.

Candidates are the show's stored episodes without the incoming platform (video, or Spotify / Apple audio). The clues,
each counted only when exactly one stored episode of the show has it:

| Clue | Agrees when |
|---|---|
| Length | within 10 seconds |
| Number | same episode number (`Episode N`, `Ep N`, `#N`, `S1E7`, leading `02` or `48.`, one to twenty spelled) |
| Title | word overlap of 0.6 or more, or 80% of the shorter title's words (three or more); show name and series tags removed |
| Opening | one of the first three sentences, or the first 12 words, are identical; sentences the show repeats removed |

Never a candidate: lengths differ by more than the greater of 5 minutes and 10%, or the season, episode or part number
differs (`[3/6]` is part 3; a podcast `EpisodeMatchRegex` verdict of `Different` also counts).

| Result | Action |
|---|---|
| Two or more clues on one episode, ahead of every other | Enrich that episode. Logs `Episode merge joined a late publication:` |
| Any other candidate (one clue, or a tie) | `HoldForPerson`. Until RPP#2308 it is added as new. Logs `Episode merge suspects a late publication:` |
| No candidate | Add as new |

Scope and limits:

- An upload that a playlist-scoped sibling podcast holds, or whose URL a TV episode, news report or film owns, is
  never joined; it is dropped as any other new find of another owner is.
- A length that is zero or unknown cannot break the length limit, so the other clues still count.
- Removed episodes stay in the comparison.
- Index merge only. URL submit and the podcast merge preview (`EpisodeMerger.FindMatch`) are unchanged.
- Podcasts only. TV shows and news organisations are unchanged: the replay did not measure them.
- Audio released 30 days or less after a video-only episode is not joined to it by clues (#1889 / #2107: a week whose
  video has not arrived does not attach to an earlier one).
- Two agreeing clues join even where the merge scorer had rejected a weaker match above.

## Held uploads (#2308)

The store, the decide API, the badge data and the pushes exist. **Nothing records a hold yet**: the indexer still adds a
suspected late upload (the table above) until slice 2 (#2349), which waits for the website page.

A hold is one document in the `LateUploadHolds` container, carrying the upload as the episode it would become and the
candidate episodes with their clues. Its id is the id the upload takes if it is added. It is in CosmosDbDownloader
backups. Open holds and "do not add" decisions never expire; other decisions expire after 30 days.

| Route | Who | Does |
|---|---|---|
| `GET LateUploads` | `curate`, `supervise`, `admin` | Every undecided upload, with `canDecide` for the caller |
| `POST LateUploads/{id}/decide` | as below | `{ choice: SameEpisode \| NewEpisode \| DoNotAdd, episodeId? }`; empty 202 |

```mermaid
stateDiagram-v2
    [*] --> Open
    Open --> Applying: curator decides
    Open --> AwaitingApproval: supervised curator chooses
    AwaitingApproval --> Applying: supervisor sends the same or another choice
    Applying --> Decided: catalogue written
    Applying --> Open: refused, or failed before any write (no supervised choice)
    Applying --> AwaitingApproval: refused, or failed before any write (supervised choice)
    Applying --> Applying: failed once a write may have happened
    Decided --> [*]
```

- A supervised curator (`curate:supervised`) never applies anything. While their choice waits, only a supervisor who
  may review them (the discovery submission rule) or an admin can settle the upload.
- While `Applying`, only the same choice may be sent again, which finishes an interrupted apply.
  A hold stays `Applying` when the apply fails from the first catalogue write on, or when such a retry fails.
- `NewEpisode` adds the upload (subjects and guests enriched, indexed for search). `SameEpisode` fills the chosen
  candidate's missing links from the upload. `DoNotAdd` writes nothing to the catalogue, and is
  refused when the podcast already has the upload (under the hold id or by one of its platform ids).
- Apply is refused (409, still held) when the podcast or the chosen episode is gone, the upload is already on another
  episode of the podcast or is a film, TV episode or news report, or the candidate has a different link for that service.
- Badge data is the R2 object `late-upload-badges`: `{ version, publishedAt, open, awaiting: [{ submitter,
  supervisors?, count }] }`, subjects hashed as for the discovery submission badge.
- Pushes open `/late-uploads`: one for uploads newly held (sent by slice 2), one when a supervised choice waits (sent
  when `discoveryReviewNotifications:Enabled`).
- Provision (`run_provision=true`) creates the container before the API is used.

## Reverse direction: republished audio on a YouTube-only episode (#1888)

Audio (Spotify or Apple) arriving long after a stored **YouTube-only** episode of the same recording is the reverse of
the rule above and has its own, stricter definition: `RepublishedAudioMatch.IsSameEpisode` (same folder). Incident:
Scott Carney Investigates, the video `48. The Brainwashing Cult of Joe Dispenza` (0:25:33, July 2024) and the Spotify
episode `The brainwashing cult of Joe Dispenza` (0:25:06, December 2026); URL submit created a second episode.

Evidence (no release window, so the bar is exact): the title stems are equal (case-insensitive; podcast name, `Episode N`
marker and a leading `N.` ordinal removed; punctuation collapsed), the stem has at least 3 words, no part / episode /
ordinal number differs (an unnumbered side is fine: a one-sided leading ordinal such as `2024 - Year in Review` vs `Year in Review` is accepted by design), a podcast `EpisodeMatchRegex` verdict of `Different` vetoes it,, and both durations are known and within the tight cross-platform
band (greater of 2 minutes or 3%, not the 5 min / 12% title-supported band). Stored episode must hold YouTube and lack
the incoming audio platform. Used by `EpisodeHelper.IsMatchingEpisode` (submit, discovery accept, staged commit; Spotify
or Apple authority) and by the indexer (`EpisodePlatformMatcher`, #1889, Jon 24 Dec 2026). Not used by the
Spotify/Apple catalogue enrichers (`CatalogueEpisodeMatcher`).

In the indexer it applies only to audio released **more than 30 days after** the video (Jon, 25 Dec 2026;
`RepublishedAudioMatch.MinReleaseGap`; exactly 30 days does not count). URL submit has no such gap. It is a fallback: it counts only when no stored
episode matches by another rule, so it cannot make this week's release-aligned episode ambiguous against last week's
under a recurring title. It is guarded by the merge scorer. Audio older than the video, or within 30 days of it, stays behind the release gate, and a title stem of fewer than 3 words (a recycled
short title) still does not match. Limits:

- A single candidate must score 36. With years between the releases the score is duration plus title, so a pair near the
  edge of the duration band can be matched and then rejected by the scorer, and added as a new episode.
- A recurring title of 3 or more words with a near-identical length will attach to a YouTube-only episode that has it
  and is more than 30 days older. A week whose video has not arrived does not attach to last week's by this rule (the
  other rules' release windows still apply).
- Several qualifying episodes go to the tie-break (minimum 60), so they usually fail as ambiguous: nothing is added.

The stored side must be a single match: when several stored episodes qualify, the existing fuzzy pick in `PodcastProcessor` chooses.

## Title equality is case-insensitive (#1973)

Submit matching (`EpisodeHelper.IsMatchingEpisode`, the cross-platform and republished-audio title checks) and the indexer
title heuristics (`EpisodePlatformMatcher`) compare titles for equality (not containment, which #1888 keeps case-sensitive: a short or numbered stem must not attach by case alone) with `StringComparison.OrdinalIgnoreCase`:
 a YouTube title "...Inside a Trans Death Cult" and a Spotify title "...Inside a trans death cult" are the same title. The
fuzzy bar (95 title-only, 70 cross-platform) and the release and duration evidence are unchanged. Pinned by
`SubmitTitleCaseInsensitiveMatchRules`.

## A later week's audio is not last week's video (#2107)

The release windows are days wide (14 days with no publishing offset), so under a recurring title this week's audio
could attach to last week's video-only episode when this week's video is missing. The indexer's `EpisodeMerger` (and
the podcast merge preview, which asks it) now refuses that pair when the audio is at least one **usual release
interval** later than the video's audio was expected (the video's release moved by the publishing offset), in calendar
days (Jon, 26 Dec 2026). The audio is then added as its own episode.

- The interval is the median gap between the latest 13 distinct release dates of the stored episodes, leaving out
  removed and ignored ones. With fewer than 3 gaps there is no interval and nothing is refused
  (`UsualReleaseInterval`).
- Only a stored episode with video and no Spotify or Apple audio is covered. Republished audio (#1889) is its own rule
  and is unchanged, as is URL submit.
- Spotify and Apple enrichment apply the same rule to the candidates they are offered (#2141), so the video's own
  audio can still be chosen over a later release's. The interval comes from the episodes the run holds for the show
  (its window plus every episode with a Spotify or Apple id). Refusals log `Spotify enrich refused a later release's
  audio:` or the `Apple` form. Once one service's audio is attached the episode is no longer video-only, so the
  other service is matched by the release windows as before. The
  `EnrichExistingEpisodesFromPodcastServices` CLI does not use these enrichers.
- Accepted risk: a show that posts audio a full interval or more after its video on purpose gets two entries, which can
  be seen and merged. On a daily show, audio dated the day after its video is a full interval.

Refusals log `Episode merge refused a later release's audio:`.
