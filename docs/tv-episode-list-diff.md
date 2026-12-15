# TV episode-list diff (read-only dry run)

RPP [#1673](https://github.com/cultpodcasts/RedditPodcastPoster/issues/1673), build-order slice (a). It answers one question for a TV show: **which aired episodes does TheTVDB list that the catalogue does not hold?** It is a dry run. It never writes to Cosmos, never stages, never submits and never touches search. Staged creation is slice (b) and the streaming-service link is slice (c).

- Service: `ITvShowEpisodeListDiff` (`TvShowEpisodeListDiff`), pure rules in `TvShowEpisodeListDiffer` (`RedditPodcastPoster.Catalogue/TvShows`).
- Console: `TvShowEpisodeListDiff --tv-show-id <guid,...> | --all [--include-specials] [--json]`. Exit code 2 when any show's upstream read failed.
- Rules tests: `PodcastServices.Tests/BusinessRules/TvShowEpisodeListDiffRules.cs`.

```mermaid
flowchart LR
  show[TvShow with TvdbId] --> svc[TvShowEpisodeListDiff]
  svc -->|GetEpisodesAsync| tvdb[(TheTVDB)]
  svc -->|GetByTvShowId, read only| cosmos[(Stored TvShowEpisode rows)]
  svc --> differ[TvShowEpisodeListDiffer]
  differ --> report[TvShowEpisodeListDiffReport]
```

## Upstream source

TheTVDB only in this slice, because it is the only client that lists a whole series (`ITheTvdbClient.GetEpisodesAsync`). `TheTvdbEpisode` gained `AirDate` (TheTVDB's `aired`, a calendar date; null when absent). `ITmdbClient` can fetch one episode at a time but cannot list a series, so a show with only a TMDB id is reported `SkippedNoTvdbId`. A TMDB season-list fallback is a possible later addition and is not needed for the Netflix proof, because the test show has a TheTVDB id.

## Matching key (decision)

An upstream episode is **present** when a stored row matches. The passes run **tier by tier across the whole upstream list** (all TheTVDB-id matches, then TMDB, IMDb, position, title+date), consuming rows as they match, so the result does not depend on upstream order and a weak title match on one episode never takes a row another episode matches by id. Each stored row satisfies at most one upstream episode.

| Tier | Key | Live for this source? |
| --- | --- | --- |
| 1 | Stored `TvdbId` equals the TheTVDB episode id | **Live.** |
| 2 | Stored `TmdbId` equals the upstream TMDB episode id | **Dormant (see below).** |
| 3 | Stored `ImdbId` equals the upstream IMDb id (case-insensitive) | **Dormant (see below).** |
| 4 | Season + episode number, only when the stored row carries both | **Dormant.** `TvShowEpisode` stores neither today, so `StoredTvEpisode.From` passes null. Implemented and tested for when they exist. |
| 5 | Normalised title (letters and digits, case-folded) equal **and** stored release within one day of the air date; the nearest release wins | **Live.** The one-day tolerance covers timezone slip (the Toxic Empire episode was dated 2 vs 3 Dec). A title alone never matches. |

Tiers 2 to 5 apply only to rows that could be this episode: a row that already carries a **different** TheTVDB id is a different episode and is never claimed by tier 2 to 5. Tiers 4 and 5 additionally require the row to have no TheTVDB id.

### Why tiers 2 and 3 are dormant

`GetEpisodesAsync` calls `series/{id}/episodes/default`. As documented for TheTVDB v4, that list returns the *base* episode record (id, name, aired, season and episode number, year and so on); `remoteIds` (TMDB and IMDb ids) are on `episodes/{id}/extended`. The client maps `remoteIds` if present, but its own list fixture carries none, so `TmdbEpisodeId` and `ImdbTitleId` are expected to be null for every listed episode and those two keys will not fire. This is **not verified against the live API** (no provider calls were made); if a real response does carry `remoteIds`, the keys start working with no code change. Until then, in practice only the TheTVDB id and corroborated title+air date match.

## Known noise and blind spots

- **Season type:** the list is TheTVDB's `default` season type (aired order, not absolute or DVD order). A show whose stored episodes were numbered another way can look different.
- **Double and multi-part episodes:** TheTVDB may list one broadcast as one row or as two. Against one stored row that appears as a missing episode (or as one match and one missing). The error direction is noise, never a hidden gap.
- **Empty or truncated list:** an unknown or deleted series answers 404, which the client turns into an empty list, and the client stops after 50 pages. An empty list is reported as `UpstreamEmpty` (not complete), but a truncated non-empty list cannot be told apart from a short series.
- **Stored rows with no TheTVDB id and no matching title and date** (for example a hand-curated title) are reported as missing even though the episode exists; that is the cost of never matching on a title alone.

## Open questions

These are not decided by this PR.

| Question | Owner | Where |
| --- | --- | --- |
| Record season and episode number on `TvShowEpisode`, so tier 4 becomes live? | Jon | [#1810](https://github.com/cultpodcasts/RedditPodcastPoster/issues/1810) |
| Stage an episode with no playable URL and link it later, or not stage until a link is found? (design sketch point 3; unanswered on the ticket) | Jon | [#1673](https://github.com/cultpodcasts/RedditPodcastPoster/issues/1673), [#1810](https://github.com/cultpodcasts/RedditPodcastPoster/issues/1810) |
| The Netflix title id for *Andrew Tate: Toxic Empire* (no id is guessed) | Jon | [#1811](https://github.com/cultpodcasts/RedditPodcastPoster/issues/1811) |
| Run the diff on a schedule, or on demand first (recommended: on demand) | Jon | [#1673](https://github.com/cultpodcasts/RedditPodcastPoster/issues/1673) |

## What is a candidate (missing)

Evaluated only for upstream episodes that matched nothing, in this order, and counted in the report:

| Upstream episode | Outcome |
| --- | --- |
| Season 0 (specials), `IncludeSpecials` off (default) | `SpecialsSkippedCount`. With the option on it is reported with `IsSpecial = true`. |
| No air date | `UndatedCount`; never assumed aired. |
| Air date after today (UTC) | `NotYetAiredCount`. |
| Claim key already in `StagedClaimKeys` | `AlreadyStagedCount`. |
| Otherwise | `Missing`. |

Removed or ignored stored rows **count as present**, so a curator's removal never resurfaces as a candidate (`Matched[].StoredRemovedOrIgnored` shows it). A removed show is skipped (`SkippedShowRemoved`); a show with no TheTVDB id is skipped (`SkippedNoTvdbId`).

## Staged episodes

No `EpisodeList` staged source exists yet. The diff takes the claim keys already staged as an input (`TvShowEpisodeListDiffOptions.StagedClaimKeys`, empty for now). The key format is fixed here so slice (b) can reuse it: `tvdb:{tvdbEpisodeId}` (`TvShowEpisodeListDiffer.ClaimKeyFor`), the key the `StagedSubmissionClaims` container will hold.

## Report

`TvShowEpisodeListDiffReport`: show id and name, TheTVDB series id, `Status` (`Completed`, `SkippedNoTvdbId`, `SkippedShowRemoved`, `UpstreamEmpty`, `UpstreamFailed`), `Error`, `StoredCount`, `UpstreamCount`, `Matched` (id pair and match kind), `Missing` (TheTVDB episode id, season, number, title, air date, TMDB and IMDb ids, `IsSpecial`, `ClaimKey`; ordered by season, number, date) and the four skip counters.

**An upstream failure is an error result, not an empty list.** `UpstreamFailed` (any TheTVDB exception, including an `HttpClient` timeout while the caller's token is live) and `UpstreamEmpty` carry a message and an empty `Missing` that must not be read as "nothing is missing"; use `IsComplete`. Only the TheTVDB call is guarded: a Cosmos failure reading the stored episodes propagates and is never labelled upstream. Caller cancellation still throws.

**Console output:** `--json` writes enums as their names; logs go to stderr so stdout carries only the report. Exit code 2 when any show is `UpstreamFailed`.
