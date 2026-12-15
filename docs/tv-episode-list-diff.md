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

An upstream episode is **present** when a stored row matches by the first rule that hits. Each stored row satisfies at most one upstream episode.

1. **Provider id**: stored `TvdbId` equals the TheTVDB episode id.
2. Stored `TmdbId` equals the upstream TMDB episode id.
3. Stored `ImdbId` equals the upstream IMDb id (case-insensitive).
4. **Season + episode number**, only when the stored row carries both. `TvShowEpisode` does not store season or number today, so the production adapter (`StoredTvEpisode.From`) passes null and this rule is dormant until a later slice records them. The matcher and its rule test are ready.
5. **Title + air date**: normalised title (letters and digits, case-folded) equal **and** stored release within one day of the air date (timezone slip; the Toxic Empire episode was dated 2 vs 3 Dec). A title alone never matches.

Rules 4 and 5 apply only to rows with **no** `TvdbId`. A row that already carries a different TheTVDB id is a different episode, so position or title cannot claim it.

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

`TvShowEpisodeListDiffReport`: show id and name, TheTVDB series id, `Status` (`Completed`, `SkippedNoTvdbId`, `SkippedShowRemoved`, `UpstreamFailed`), `Error`, `StoredCount`, `UpstreamCount`, `Matched` (id pair and match kind), `Missing` (TheTVDB episode id, season, number, title, air date, TMDB and IMDb ids, `IsSpecial`, `ClaimKey`; ordered by season, number, date) and the four skip counters.

**An upstream failure is an error result, not an empty list.** `UpstreamFailed` carries the message and an empty `Missing` that must not be read as "nothing is missing"; use `IsComplete`. Cancellation still throws.
