# Playable audit log: design and cost note (#1937)

Status: **design for Jon's sign-off. No code, no infra.** Slice 1 of #1937. Build slices are separate tickets, created only after the open decisions below are answered.

Jon, 20 Dec 2026: every update to a playable (episode, TV episode, news report, film) gains an audit entry (who / what / when / details); curator edits and every system write count; **no no-op writes** (a write that changes nothing must not happen, so no `_ts` bump and no entry). Lazy start: the log begins on a playable's first update after the feature ships; no backfill.

## Open decisions for Jon

| # | Decision | Recommendation |
|---|----------|----------------|
| D1 | Storage: embedded in the playable document, or a dedicated container | Dedicated container `PlayableAuditLog`, one item per entry |
| D2 | Failure semantics: audit write failure blocks the update, or never blocks | Never block; log a Warning with a stable prefix; accept a rare gap |
| D3 | Retention: per-item `ttl` and any per-playable count cap | 365 days `ttl` plus a count cap of 200 entries per playable (see Retention) |
| D4 | Keep a denormalised `lastUpdate` stamp on the playable (tiny, same write) so list views need no audit read | Yes |
| D5 | Unattributed writes (no actor set by the host): refuse, or record `system:unattributed` and warn | Record and warn; a business-rules test fails the build for any known host that does not set an actor |
| D6 | Backup: include the audit container in CosmosDbDownloader dumps, or exclude with a reason | Exclude, with the reason below (derived history, 365 day window, continuous backup covers 7 days) |
| D7 | Before/after policy: values stored inline up to a limit, field name only above it | 256 chars per value, 4 KB per entry (see Details) |
| D8 | Read surface in slice 4: per-playable history endpoint only, or also a cross-playable "recent activity" feed | Per-playable first; the feed later, on a separate partitioned-by-day projection if wanted |
| D9 | The no-op skip is part of the same persistence change, or lands first as its own slice | First, on its own (it saves RU with no audit dependency; see Slices) |
| D10 | Whether `PATCH` by a curator whose request changes nothing returns the same 202 (recommended) or a distinct outcome | Same 202, no write |
| D11 | The stable task-name set (below) | As listed; Jon edits the set |

## Where updates happen today

Every playable kind has its own split-container repository in `RedditPodcastPoster.Persistence` (episode: `EpisodeRepository`, partition `podcastId`; TV episode: `TvShowEpisodeRepository`, `tvShowId`; news report: `NewsReportRepository`, `newsOrganisationId`; film: `FilmRepository`, partition = film id). Write entry points:

- **Blind upserts, no before-image:** `TvShowEpisodeRepository.Save` (`container.UpsertItemAsync`, line 135), `NewsReportRepository.Save` (line 156), `FilmRepository.Save` (`UpsertItemAsync`, then `fileKeyClaims.Acknowledge`).
- **Upsert with a point read:** `EpisodeRepository.Save` reads the existing episode first (`GetEpisode`, for the homepage counts and podcast latest-release), then `UpsertItemAsync`. The before-image already exists here at no extra RU.
- **ETag-guarded replace:** `EpisodeRepository.TryReplace`, `FilmRepository.TryReplace` (`FilmDocumentUpdate.Apply` / `Update(id, mutate)`), and the TV / news patch helpers (`CataloguePlayableFieldPatchOperations`, `CatalogueParentIndexerPatchOperations`).
- **Surgical patch:** `EpisodeRepository.PatchGuests` (`PatchOperation.Set("/guests", ...)`).
- **Deletes** (`Delete`, `DeleteMany`, moves between parents) are not updates of the playable; they are out of scope for entries (a tombstone entry is not recommended: the playable and its log would have different lifetimes).

Callers that save playables (not exhaustive; `Save(` grep over `Class-Libraries`, `Cloud`, `Console-Apps`, excluding tests):

| Caller | Where | Kind of write |
|--------|-------|---------------|
| Indexer enrichment (episodes) | `PodcastUpdater.cs:214` (enriched), `:221` (filtered/removed), `:229` (merged), `:248` (added) | system |
| Indexer subjects / guests enrichment | `RedditPodcastPoster.Indexing/Services/Indexer.cs:344` | system (saved only when subjects/guests changed) |
| Parent (TV show / news org) indexing | `CatalogueParentsUpdater.cs:729` (TV episodes), `:777`, `:857` (news reports) | system, saves `outcome.ChangedPlayables` |
| YouTube thumbnail recheck | `RecentYouTubeThumbnailRechecker.cs:227` | system |
| YouTube categoriser | `YouTubeUrlCategoriser.cs:520` | system |
| Social post flags | `TweetPoster.cs:118,153`, `BlueskyPoster.cs:94`, `CataloguePlayableSocialPosts.cs:245,252` | system (post state) |
| Curator edits (Api) | `EpisodeUpdateService.cs:242`, `TvShowEpisodeService.cs:119`, `NewsReportService.cs:101`, `EpisodePublishService.cs:199,233`, `PodcastUpdateService.cs:315` (podcast default-language change cascades to episodes) | person |
| Curator moves / attach / restore | `EpisodeAttachRestoreService.cs:177`, `EpisodePodcastMoveService.cs:148`, `EpisodeTvShowMoveService.cs:162`, `EpisodeFilmMoveService.cs:140`, `NewsReport*MoveService.cs`, `TvShowNewsShowMoveService.cs:375` | person (these also delete a row elsewhere; see PostStateCarry below) |
| Submit / staged commit | `SubmitPlanCommitter.cs:59,78,81,84` | person or system (creates; a create is not an update, see Entry rules) |
| Console tools | `CategorisePodcastEpisodes`, `EnrichExistingEpisodesFromPodcastServices`, `EnrichPodcastWithImages`, `EnrichYouTubeOnlyPodcasts`, `EpisodeLanguageBackfill`, `FindDuplicateEpisodes`, `HydrateEpisodePodcastProjections`, `MergeTvShows`, `RemoveEpisodes`, `AddAudioPodcast`, `CosmosDbUploader` | system (console, by name) |

`PostStateCarry.Carry` (AGENTS.md domain convention) moves social-post state with an item in the same write; a move into another container is a create on the target plus a delete on the source. The audit entry on the target records `moved-in` with the source parent id; the source entries stay under the source id and expire by `ttl` (their playable id no longer exists, so they are unreachable except by the old id). This is the one place where history is not carried; a carry of the log is deferred (open point, not a decision for slice 1).

## Entry shape

One item per entry, in a dedicated container.

```
{
  "id":        "<playableId>:<etag-after>",      // deterministic: a retried write cannot duplicate
  "playableId":"<guid>",                          // partition key
  "kind":      "Episode | TvShowEpisode | NewsReport | Film",
  "at":        "2026-12-21T10:15:00Z",           // UTC, ISO-8601 with Z (UtcDateTimes rule)
  "actor":     { "kind": "person | system", "subject": "auth0|...", "task": "IndexerEnrichment", "clientId": "<m2m client id|null>" },
  "op":        "update | moved-in | restored | removed | unremoved",
  "fields":    [ { "f": "title", "b": "old", "a": "new" }, { "f": "description", "changed": true } ],
  "truncated": false,
  "ttl":       31536000
}
```

Names are short and compact (same spirit as `CompactSearchRecord`); no `V2` / `Legacy` names. The type is `PlayableAuditEntry`.

### Who

- **Person:** the Auth0 token subject from `ClientPrincipal.Subject` (JWT `sub`, the `NameIdentifier` claim), resolved in the Api handler. No email, name or other profile data is stored (PII: the subject is an opaque id; mapping to a person stays in Auth0).
- **System:** a stable task name from the set below, plus the M2M `client_id` (the token's `azp` / `client_id` claim) where the call came from a machine token (for example the search index writer). A system actor has no `subject`.
- Staged-submission commits: the person is the committing curator; the submitter's subject is recorded once in `details` of the create, not on later entries.

### Stable task-name set (proposal for D11)

`IndexerEnrichment`, `IndexerParentIndexing`, `IndexerPodcastMerge`, `YouTubeThumbnailRecheck`, `YouTubeCategoriser`, `ParentMetadataRefresh`, `SocialPostTweet`, `SocialPostBluesky`, `SocialPostCatalogue`, `DiscoveryFunction`, `ApiInternalJob`, and console tools by project name (`Poster`, `IndexConsole`, `FilmSearchPusher`, `CategorisePodcastEpisodes`, `EnrichExistingEpisodes`, `EpisodeLanguageBackfill`, `FindDuplicateEpisodes`, `RemoveEpisodes`, `MergeTvShows`, ...). Implemented as a closed set of string constants (one static class), with a business-rules test that every host (Indexer functions, Discovery functions, each console `Program`) registers exactly one. The #1931 PR body lists the code-found candidates; this set is the decision for D11.

### What / when

`at` is the writer's UTC time from `TimeProvider`. `op` is the semantic label (`update` by default). Field names are the document property names.

### Details: before/after diff policy (D7)

- Compare the loaded document to the document to be written, as JSON trees, ignoring the volatile members: `_ts`, `_etag`, `_rid`, `_self`, `_attachments`, and the `lastUpdate` stamp (D4). Arrays of scalars are compared as whole values; arrays of objects (services, trailers, subjects) are recorded at the property level ("services changed"), not element-level.
- A value is stored inline (`b` / `a`) only when each side is a scalar of at most 256 characters; otherwise the field is recorded as `{ "f": "description", "changed": true }`. Names only, always, for: descriptions, `image` / URLs of artwork, anything the Episode holds as free text over the limit.
- Entry cap 4 KB. Fields are added in document order until the cap; the rest are dropped and `truncated` is set, with the number dropped in `more`.
- Never store: tokens, handles resolved from secrets, credentials, request headers, raw request bodies.
- Social-post flags and ids: `{ "f": "posted", "b": false, "a": true }` is fine (booleans); post ids are opaque and short, stored inline.

## Where it is written (one write path)

The entry is produced in the repository layer, so a caller cannot skip it. Four repositories, one shared component:

1. A `PlayableWritePolicy` (name provisional) used by all four repositories. It gets the before-image, decides no-op, writes the playable, then appends the entry.
2. The actor comes from an ambient `IAuditActorAccessor` (an `AsyncLocal` scope). The Api handler sets it from `ClientPrincipal` (`HasScope` is already evaluated there); each Function activity / console `Program` sets its task name at startup. Repositories never take the actor as a parameter, so no caller can pass the wrong one by omission (decision D5 for the unset case).
3. **Order and atomicity.** The playable and its entry are in different containers (and a different partition key), so a Cosmos `TransactionalBatch` is not possible. Sequence: (a) playable write with ETag; (b) on success, append the entry with the deterministic id `<playableId>:<newEtag>` (the ETag returned by the write); a retry is idempotent (409 on the id is treated as success).
4. **Outbox alternative (rejected for slice 1):** write the entry into the playable's own document (an embedded pending list), then a worker moves it. It gives atomicity with the update but writes the log into the playable document, which flows to every projection (below), and needs a worker. Revisit only if D2 becomes "must not lose entries".

### Embedded array in the playable (D1 option A, not recommended)

Same write, atomic, no new container, no extra RU per update. Rejected for the reasons that matter here: the document grows on every write (a capped 200-entry array at about 0.5 KB is up to 100 KB, 50 times a typical episode row, re-sent on every upsert and read by every query that does `SELECT *`), it leaks into search, backups, DatabasePublisher and PublishR2 unless every projection is changed, and the Azure pull indexers see a larger document. A dedicated container keeps the playable rows as they are.

## Container (infra, build slice only)

Pattern: the same as `StagedSubmissions`, `DiscoveryIdentityHolds`, `BacklogConfirmJobs` in `Infrastructure/cosmos-db.bicep`.

- Name `PlayableAuditLog`; `cosmosdb:PlayableAuditLogContainer` in `CosmosDbSettings`; explicit factory `CreatePlayableAuditLogContainer()` (container factories are explicit).
- Partition key `/playableId` (history of one playable is a single-partition read; point writes). `defaultTtl: -1` (per-item `ttl` on).
- **Indexing policy:** exclude everything (`/*`), include only `/playableId/?` and `/at/?`. The log is only written and read per playable in time order, so a minimal policy cuts the write RU. (`ORDER BY at DESC` within a partition needs the range index on `/at`; `fields[]` is never queried.)
- Serverless account: no standing RU cost.
- Not a `LookUps` item (AGENTS.md: dedicated containers for operational state).

### Exclusions (all by construction, with tests)

- **Backups:** `CosmosContainerBackupCatalogue.Excluded["PlayableAuditLogContainer"]` with the reason (D6): *"PlayableAuditLog: per-playable change history with a per-item ttl (#1937); derived, a 365 day window, and the 7-day continuous backup covers it; a backup would grow with every system write."* The existing business-rules test (`CosmosDbSettings` reflection, #1765) forces this entry. If Jon decides to back it up, move it to `Downloadable` and add a `DownloadContainerSelection` name instead.
- **Search:** documents are built from explicit projections (`CompactSearchRecord`, `D1SearchDocuments`), so nothing flows unless a field is added; the audit container is not in `cultpodcasts-ds` (the Azure data sources list the existing containers by name) and the D1 reconcile reads playable containers only.
- **DatabasePublisher and PublishR2:** both read playable repositories; neither reads the new container. A business-rules test asserts the audit container is absent from their container lists, as is done for `DiscoveryIdentityHolds`.
- **The `lastUpdate` stamp (D4)** is on the playable but is not in `CompactSearchRecord` or the published JSON unless a later slice adds it to a DTO on purpose; the tests assert it is absent from search and R2 outputs.

## Failure semantics (D2)

Recommended: **an audit write never blocks the update.** The playable is the product; the log is an aid. If step (b) fails (throttling beyond the existing `CatalogueBulkWrite.RetryThrottled` retries, a transient 5xx): log a Warning with the stable prefix `PlayableAudit.WriteFailed` (App Insights keys off prefixes, AGENTS.md), include playable id, kind, task and `status`, and continue. Cost: a rare gap in the log. Mitigation: the Warning is alertable and the entry is reconstructable from `_ts` and the playable.

The alternative (**block**: fail the update when the entry cannot be written) is only right if the log is compliance-grade. It turns an audit-container outage into a catalogue-wide write outage (the hourly Indexer would fail every pass), which the "never block" path avoids. It is Jon's call (D2).

The reverse order (entry first, then the playable) was considered: it makes gaps impossible but writes entries for updates that never land (ETag conflicts on `TryReplace` are normal), so the log would claim updates that did not happen. Rejected.

## No-op writes (Jon's decision) and the trace

Rule: the single write path compares the document to save with the loaded document; **equal (after ignoring volatile members) means no Cosmos write, no `_ts` bump, no entry.** Entry rule: every ACTUAL update.

Mechanism per repository:

- `EpisodeRepository.Save`: the before-image is already read (`GetEpisode`); compare it, skip the upsert, and still evaluate the homepage-count and podcast latest-release side effects only if the stored state differs (they already depend on the before/after state).
- TV episode, news report, film `Save`: today a blind upsert with no before-image. Adding the point read costs about 1 RU per KB read (rule of thumb, unverified here), versus about 5.5 RU per KB for a write (rule of thumb); a skipped no-op therefore saves roughly 4 RU per KB, and the read is paid on every save. It nets positive when more than about a fifth of the saves are no-ops (read cost / write cost, with the document size cancelling). The trace below measures that fraction; if it is low for TV and news, keep their read-modify-write callers on `TryReplace` with the ETag they already hold and skip the extra read.
- ETag-guarded: compare against the document read for the ETag; on a no-op skip, return the same success. A 412 on a real write is unchanged.
- `ParentMetadataVersion` is a real stored field, so it takes part in the comparison. A child is rewritten when the parent's `_ts` moved since the child last recorded it; if the parent write is itself skipped as a no-op, the parent's `_ts` does not move and the child is left alone. See risks.

### Trace of which paths can save an unchanged playable

Statically traced (file:line above). Measured volume per hourly pass and RU are **not available without production reads, which this slice does not do** (Jon's rule: no production queries without his typed approval). The measurement plan, using the repo's cost-probe conventions (Warning or above, `updateMs` only, stable prefixes) is a build-slice-0 PR: at the persistence layer count, per caller task, `saves`, `noopCandidates` (equal after the volatile members are ignored), `requestCharge` summed, logged once per pass as a Warning `PlayableWriteProbe task='...' saves='N' noop='M' ru='R'`. That probe is read-only, changes no writes, and its first week of data gives the real no-op fraction for the cost-analysis note.

Paths and why each can save an unchanged playable (static reading):

| Path | Evidence | Can be a no-op? |
|------|----------|-----------------|
| `PodcastUpdater.cs:229` merged episodes (`MergedEpisodes.Select(x => x.Existing)`) | Existing episodes are saved after an in-place merge; a merge that finds nothing new still lists the episode | Likely, the main suspect |
| `PodcastUpdater.cs:214` enriched | `UpdatedEpisodes` is set when an enricher reported change, but an enricher can report change for a value it re-wrote identically | Possible |
| `Indexer.cs:344` subjects / guests | Guarded by `Additions.Any() \|\| Removals.Any()` | Unlikely |
| `CatalogueParentsUpdater.cs:729,777,857` | Saves only `outcome.ChangedPlayables`; logs `changed=N` | Depends on how `ChangedPlayables` is computed; the probe settles it |
| `RecentYouTubeThumbnailRechecker.cs:227` | Applies the new image and saves; an unchanged image re-saves the same row | Possible (image identical) |
| `YouTubeUrlCategoriser.cs:520` | Saves `current` after categorising | Possible |
| Parent-metadata refresh (`Playable.ApplyParentMetadata` family; `Episode.cs:207`, `NewsReport.cs:108,168`) | `ParentMetadataVersion` is the parent's `_ts`; a parent write bumps every child's version, so a no-op parent write cascades into a rewrite of every child | A parent no-op skip (podcast, news organisation, TV show, news show writes) is the highest-leverage place; it prevents the cascade at the source. Out of the playable scope of this ticket but listed so the build slices include it |
| `TweetPoster.cs:118,153`, `BlueskyPoster.cs:94` | Save after post; the flags change | No (a real change) |
| Console tools | Run on demand | Not hourly; no volume concern |
| Curator PATCH (`EpisodeUpdateService.cs:242`) | A form submit with unchanged fields | Yes, curator-visible (D10) |

Cosmos cost reduction: skipping no-ops is a standalone saving (a write is the expensive operation; it also cuts the Azure pull-indexer and D1 reconcile work, which key off `_ts`). **Add to `docs/post-migration/cost-analysis.md` once the probe has run**: the measured no-op fraction and RU saved per day. Until then this note records only the mechanism and the estimate method, not a figure.

### Risks: callers that rely on `_ts` moving on a no-op

- **Azure AI Search pull indexers** use the Cosmos `_ts` high-water mark for change tracking: with no-op skipping a playable is re-indexed only when it really changed. Intended, but any playable that is "refreshed" today by a resave (including a forced re-index by re-saving rows with `EpisodeServiceBackfill` / `HydrateEpisodePodcastProjections`) will no longer be re-indexed that way. The substitute is the existing index-rebuild routes and the `FilmSearchPusher` bulk path (which AGENTS.md says to keep).
- **D1 search sync and reconcile** (`D1SearchCatalogue`, `D1SearchChangeFeed`, `D1SearchReconcile`): select playables by `Timestamp >= watermark` and for episodes also whose podcast's `_ts` moved (`Math.Max(episode.Timestamp, podcast.Timestamp)`). Same effect as above; the reconcile's weekly sweep is the safety net.
- **`ParentMetadataVersion` cascade:** children compare their stored parent version with the parent's current `_ts`. With the parent no-op skip the parent `_ts` stops moving on a no-op, so the children stop being rewritten; a parent change that a child needs still moves `_ts`. No reliance on a no-op bump found.
- **Anything that "touches" a row to trigger a downstream** (a resave to make search pick it up, a resave after a kind transfer): list in the build slice by grepping `Save(` callers whose only purpose is a refresh; none were identified in the static pass above beyond the backfill consoles.
- **#1931 `_ts` anchor:** dropped by Jon (no reliance).
- **Discovery results** use `_ts` for the overdue clock (`DiscoveryResultsRepository.cs:84,108`); they are not playables and are out of scope, so their rewrite-on-release behaviour is unchanged.
- **Optimistic concurrency:** a skipped no-op leaves the ETag unchanged, so a concurrent writer is not spuriously rejected. This is a benefit, not a risk.

## "Last updated" semantics

- No log yet for a playable: show `_ts` as **"last written (inferred)"** (moves on system rewrites; never a curator edit time).
- From the first logged update: **"last updated" = the newest entry's `at`**, never `_ts`.
- With D4, `lastUpdate { at, actor.kind, actor.task? }` is written onto the playable in the same write (excluded from the diff and from the no-op comparison), so lists read it from the row with no audit query. If D4 is declined, a list needs one `SELECT TOP 1 ... ORDER BY at DESC` per row (about 3 RU each, partition-local).

## Retention (D3)

- **Per-item `ttl`:** one value for every entry, set by the writer. Options: 90 / 180 / 365 days. Recommended 365: curator edits are the point of the log; a year is one season of editing; and storage is small (see cost).
- **Per-playable count cap (the ticket's "mandatory cost control"):** `ttl` alone does not bound a hot playable. Proposal: coalesce entries from the *same system task* on the *same playable* within one pass into one entry (one `fields[]`), and cap at 200 entries per playable by a daily trim in the Indexer (query the partition's count, delete the oldest beyond 200). The trim is a build slice of its own and can be skipped while volume is low.
- **Size guards:** value 256 chars; entry 4 KB (Cosmos item limit is 2 MB, the guard is for cost not for the limit); an entry that cannot fit is written with `truncated`.

## Cost estimate

No production data was read for this note. Everything below is a stated-assumption estimate; the `PlayableWriteProbe` replaces it with measured numbers.

Assumptions:

- A1. Entry about 0.6 KB; indexing policy trimmed to two paths. Write cost about 5 RU per entry (rule of thumb: roughly 5.5 RU for a 1 KB item with default indexing; a trimmed policy is lower, 5 is conservative).
- A2. Serverless, so cost is RU consumed plus storage. The repo's own observation (`docs/post-migration/cost-analysis.md`): the "1M RUs: about £3/month" line is the meter's monthly cost for the account's actual consumption, not a price per RU, so it is not used as a rate. Rates used are Azure's published serverless list prices as I recall them (not verified in this repo, as of Dec 2026): about $0.25 per 1M RU, about £0.19 per 1M RU, and about £0.19 per GB-month of storage.
- A3. `W` = real updates that write an entry per day (after no-op skipping). The no-op skip is separate and only reduces `W`.
- A4. Continuous-7-day backup storage is free (cost-analysis note, unverified until billed).
- A5. A person's PATCH is one entry; a system pass is one entry per changed playable.

| Scenario | W per day | Entry RU / month | RU cost / month (£0.19 per 1M) | Entries stored (365 d ttl) | Storage | Storage cost / month (£0.19 per GB) | Total / month at steady state |
|----------|-----------|------------------|------------------|-----------------------------|---------|---------|---------|
| Quiet (a few curator edits, a few new episodes per hour) | 300 | about 45k | about £0.01 | about 110k | about 0.07 GB | about £0.01 | about £0.02 |
| Typical (hourly indexer touches several hundred rows a day) | 3,000 | about 450k | about £0.09 | about 1.1M | about 0.7 GB | about £0.13 | about £0.22 |
| Heavy (every pass rewrites changed rows across hundreds of podcasts) | 30,000 | about 4.5M | about £0.86 | about 11M | about 6.6 GB | about £1.25 | about £2.11 |

Per-save overhead (not per entry): the before-image point read on TV, news and film saves is about 1 RU per KB of document (a typical row of 2 to 4 KB is 2 to 4 RU), paid on every save, even skipped ones; the Episode save already pays it. At 30,000 saves a day that is up to about 100k RU a day (3M RU a month, about £0.57 at the list rate) and is why D9 puts the no-op skip first, so it pays for its own read before any entry is written.

What the table says: at the typical volume the log costs pennies a month (about £0.22 with a full year of storage); the heavy scenario is the one to keep from happening by (1) the no-op skip (it removes entries that would have been written for nothing), (2) coalescing a pass's changes into one entry, (3) the trimmed index policy. Per-host split (Indexer, Api, Discovery, consoles) comes from the probe, per task name.

Compare with the standing cost: Cosmos is about £10 of a £22.68 monthly bill (cost-analysis.md), so the typical scenario adds about 2% and the heavy scenario about 21% (£2.11 on £10.02, storage at its one-year steady state; the first months are lower). Even the heavy case is small in money terms, so the main reasons for the probe and the no-op skip first are measuring what actually writes and avoiding pointless rewrites, not the entry bill.

## Read surface (D8)

- **Slice 3 (per-playable history):** `GET api/{kind}/{id}/audit?cursor=...` returns entries newest first (partition-scoped `ORDER BY at DESC`, a page of 50). Scope: `curate`. It is a query (CQRS: no state change). The DTO is `[ExportContract]` so the website and mobile clients get the TypeScript types from the exporter.
- A curator view (website) shows who / when / what with the `fields[]` before/after where present. Out of scope for this repo's slice.
- **Not recommended yet:** a cross-playable "recent activity" feed. A global query needs a cross-partition scan or a second projection keyed by day; add only if Jon wants it (D8).

## Rollout slices (each is its own ticket; each PR closes its own ticket)

0. **Probe (read-only):** `PlayableWriteProbe` at the persistence layer: saves, no-op candidates and RU per task, Warning-level, prefix stable. No behaviour change. Output feeds the cost-analysis note.
1. **No-op skip (D9):** the shared compare-and-skip in the four repositories (and the parent writes that cascade through `ParentMetadataVersion`), with business-rules tests whose `DisplayName` states the rule ("a save that changes nothing does not write and does not move _ts"). Risk list above is re-checked here, including a grep of refresh-by-resave callers.
2. **Actor plumbing:** `IAuditActorAccessor`, the task-name constants, every host sets its actor; a test that every host registers one. No container yet. Confirm that the M2M client id claim (`azp` / `client_id`) is present on a machine token: `ClientPrincipal` has no accessor for it today (only `Subject` and `HasScope`), so this slice adds one and a test with a real-shaped M2M token.
3. **Container and writer:** bicep + `CosmosDbSettings` + factory + `CosmosContainerBackupCatalogue` exclusion + `PlayableAuditEntry` + the writer in the four repositories, behind a config flag (default off; absent = off, no provision needed to ship dark, as `indexer__ParallelPasses`). Tests first. An ADR (0008) recording D1 to D11 as signed. This is the largest slice: split it when the tickets are cut into (3a) infra, being bicep, `CosmosDbSettings`, factory, backup-catalogue exclusion and the ADR, and (3b) the writer in the four repositories behind the flag.
4. **Read API + `ExportContract` DTO** for per-playable history.
5. **Retention trim and coalescing** (only if the probe shows a hot playable).
6. **Curator view** (website repo; companion ticket).

Provisioning in slice 3 uses the normal `run_provision` flow; do not bypass the provision latch (AGENTS.md).

## Tests to write first (slices 2 and 3)

- A save that changes nothing does not write, does not move `_ts`, writes no entry.
- A curator PATCH writes exactly one entry with the token subject; an Indexer enrichment writes one with the task name and no subject.
- An M2M token's `client_id` is recorded on a system entry.
- An entry write failure does not fail the update (D2 as signed) and logs `PlayableAudit.WriteFailed`.
- A retried write does not duplicate (deterministic id).
- A value over the limit is recorded by name only; an entry over 4 KB is truncated and flagged.
- The audit container is absent from search documents, DatabasePublisher and PublishR2 inputs, and is in `CosmosContainerBackupCatalogue.Excluded` with a reason.
- A legacy playable (no log) reports "last written (inferred)"; after its first logged update it reports the entry time.

## Unverified in this note

- RU figures are rules of thumb and the repo's own bill line, not measurements.
- Whether each of `ChangedPlayables`, `MergedEpisodes` and `UpdatedEpisodes` includes unchanged rows (static reading only; the probe settles it).
- The Azure pull indexers' use of the `_ts` watermark is stated in [search-platform/sync-and-replication.md](search-platform/sync-and-replication.md) (hourly pull, `_ts` watermark; D1 drip window on `_ts`); the data-source definitions themselves were not inspected.
- The exact list of console hosts and Function activities that write playables (the caller table is from a grep, not a proof of completeness).
