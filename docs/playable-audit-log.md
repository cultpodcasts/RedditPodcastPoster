# Playable audit log: design and cost note (#1937)

Status: **revised 22 Dec 2026 (#1988), awaiting Jon on the open items below. No code, no infra.** Slice 1 of #1937. Build slices are separate tickets, created only after the open items are answered. The first version (PR #1969) proposed a dedicated `PlayableAuditLog` container; Jon replaced it with an embedded member (below).

Jon, 20 Dec 2026: every update to a playable (episode, TV episode, news report, film) gains an audit entry (who / what / when / details); curator edits and every system write count; **no no-op writes** (a write that changes nothing must not happen, so no `_ts` bump and no entry). Lazy start: the log begins on a playable's first update after the feature ships; no backfill.

Jon, 22 Dec 2026 (side chat): "no auditEntry container. let's have it as a member of playables: auditLog: auditRecord[]" and "Saves are ok. dont expect many audit records. we can look at removaing full entity saves and introduce patching later".

## Decisions

Signed by Jon (22 Dec 2026), no longer open:

| # | Decision | Outcome |
|---|----------|---------|
| D1 | Storage | **Embedded** `auditLog: AuditRecord[]` on each playable. No `PlayableAuditLog` container, no bicep, no `CosmosDbSettings` entry |
| D2 | Failure semantics | Moot: the record is in the same document write as the update, so they succeed or fail together |
| D3 | Retention | No per-item `ttl`. Cap the array and prune the oldest on write (cap value still open, see below) |
| D4 | `lastUpdate` stamp | Dropped. The newest `auditLog` entry stands for it |
| D6 | Backups | Included automatically: CosmosDbDownloader dumps the playable containers, so the member goes with them. No catalogue change |
| D7 | Diff policy | 256 chars per value, 1 KB per record |
| Saves | Full-entity saves | Accepted for now. Patch-based writes are a later follow-up and do not block this work |

**Still open for Jon** (only these):

| # | Decision | Recommendation |
|---|----------|----------------|
| Cap | Cap on `auditLog` length per playable | 50 records (Jon expects few; at 1 KB max per record the worst case is about 50 KB per playable, typical far less) |
| D5 | Unattributed writes (no actor set by the host): refuse, or record `system:unattributed` and warn | Record and warn; a business-rules test fails the build for any known host that does not set an actor |
| D8 | Read surface: per-playable history only, or also a cross-playable "recent activity" feed | Per-playable first. With the log embedded a cross-playable feed has no index to read; it would need a separate projection, so only if Jon wants it |
| D9 | The no-op skip lands first as its own slice, or inside the audit change | First, on its own (it saves RU with no audit dependency; see Slices) |
| D10 | A curator `PATCH` that changes nothing: same 202 with no write, or a distinct outcome | Same 202, no write |
| D11 | The stable task-name set | As listed under Who; Jon edits the set |

## Where updates happen today

Every playable kind has its own split-container repository in `RedditPodcastPoster.Persistence` (episode: `EpisodeRepository`, partition `podcastId`; TV episode: `TvShowEpisodeRepository`, `tvShowId`; news report: `NewsReportRepository`, `newsOrganisationId`; film: `FilmRepository`, partition = film id). Model types: `Episode`, `TvShowEpisode` and `NewsReport` subclass the abstract `Playable` (`Class-Libraries/RedditPodcastPoster.Models/Catalogue/Playable.cs`); `Film` (`Models/Films/Film.cs`) does **not** (it derives from `Publisher` and implements `IPlayable`), so a member put on `Playable` alone misses films. Write entry points (line numbers as read on 22 Dec 2026):

- **Blind upserts, no before-image:** `TvShowEpisodeRepository.Save` (`container.UpsertItemAsync`, line 135), `NewsReportRepository.Save` (line 156), `FilmRepository.Save` (`UpsertItemAsync`, then `fileKeyClaims.Acknowledge`).
- **Upsert with a point read:** `EpisodeRepository.Save` reads the existing episode first (`GetEpisode`, for the homepage counts and podcast latest-release), then `UpsertItemAsync`. The before-image already exists here at no extra RU, so the append needs no extra read.
- **ETag-guarded replace:** `EpisodeRepository.TryReplace`, `FilmRepository.TryReplace` (`FilmDocumentUpdate.Apply` / `Update(id, mutate)`), and the TV / news patch helpers (`CataloguePlayableFieldPatchOperations`, `CatalogueParentIndexerPatchOperations`). These hold a document read for the ETag, so they also have the before-image.
- **Surgical patch:** `EpisodeRepository.PatchGuests` (`PatchOperation.Set("/guests", ...)`). A patch cannot append to a capped array and prune in one step safely without an ETag guard; it needs the same read-modify-write or a patch `Add` on `/auditLog/-` plus a prune (see Write path).
- **Deletes** (`Delete`, `DeleteMany`, moves between parents) are not updates of the playable; no record is written for them (the record would die with the document).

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
| Curator moves / attach / restore | `EpisodeAttachRestoreService.cs:177`, `EpisodePodcastMoveService.cs:148`, `EpisodeTvShowMoveService.cs:162`, `EpisodeFilmMoveService.cs:140`, `NewsReport*MoveService.cs`, `TvShowNewsShowMoveService.cs:375` | person (these also delete a row elsewhere; see Moves) |
| Submit / staged commit | `SubmitPlanCommitter.cs:59,78,81,84` | person or system (creates; a create is not an update, see Entry rules) |
| Console tools | `CategorisePodcastEpisodes`, `EnrichExistingEpisodesFromPodcastServices`, `EnrichPodcastWithImages`, `EnrichYouTubeOnlyPodcasts`, `EpisodeLanguageBackfill`, `FindDuplicateEpisodes`, `HydrateEpisodePodcastProjections`, `MergeTvShows`, `RemoveEpisodes`, `AddAudioPodcast`, `CosmosDbUploader` | system (console, by name) |

### Moves

A move into another container is a create on the target plus a delete on the source (`PostStateCarry.Carry` moves social-post state in the same write, AGENTS.md). With an embedded log the history is a property of the document, so a move **can carry the existing `auditLog` to the target** and append a `moved-in` record naming the source parent id. That removes the "history is not carried" gap of the container design; the carry is added next to `PostStateCarry.Carry` so an attach/merge route that deletes a row cannot forget it (same rule as the post-state domain convention). Whether to carry is a small build decision, not an open item for Jon.

## The member: `AuditRecord`

`auditLog` is a list of `AuditRecord`, newest last (append order), on each playable document.

```
"auditLog": [
  {
    "at":    "2026-12-21T10:15:00Z",        // UTC, ISO-8601 with Z (UtcDateTimes rule)
    "actor": { "kind": "person | system", "subject": "auth0|...", "task": "IndexerEnrichment", "clientId": "<m2m client id|null>" },
    "op":    "update | moved-in | restored | removed | unremoved",
    "fields":[ { "f": "title", "b": "old", "a": "new" }, { "f": "description", "changed": true } ],
    "truncated": false
  }
]
```

- Type name `AuditRecord`; names are short and compact (same spirit as `CompactSearchRecord`); no `V2` / `Legacy` names. No `id` and no `ttl`: the record is not a Cosmos item, and a write is one document write so a retry cannot half-apply (D2 moot). A retried write whose ETag guard already succeeded is a 412 and re-reads, so it does not append twice.
- **Serializer and naming:** the Models use System.Text.Json (`[JsonPropertyName("podcastId")]` etc. in `Episode.cs`), camelCase names. The property is `[JsonPropertyName("auditLog")] public List<AuditRecord>? AuditLog`, **omitted when null/empty** (`JsonIgnore(Condition = WhenWritingNull)`; null until the first update, so legacy rows and the lazy start need no migration and an untouched row stays byte-identical). It must be declared on `Playable` **and** on `Film` (or a shared interface/base both take), because `Film` is not a `Playable`. Check the Cosmos serializer options used by the split-container repositories honour the attribute (unverified: not read).
- **`[ExportContract]` implication:** `[ExportContract]` types are DTOs in `Api.Dtos` (`Cloud/Api/Contracts/ExportContractAttribute.cs`); generated TypeScript, JSON Schema and Zod come only from those DTOs. Models are not exported, so adding `AuditLog` to the model does not by itself reach the contracts. The risk is a DTO mapper that copies every model property or a DTO that derives from / embeds a model. Rule: `auditLog` must **not** appear on any existing exported/public DTO (`EpisodeDto`, `TvShowEpisode*`, `NewsReport*`, `Film*`, the `Public*` DTOs, the post projections). The read API (D8) adds its own **separate** DTO (`AuditRecordDto`) on a dedicated route; it is not a field of the playable DTOs. A contract test asserts no exported DTO has a property named `auditLog` (see the matrix).

### Entry rules

Every ACTUAL update appends one record (after no-op detection). A create is not an update (it starts with no log; the first update starts it; Lazy start). A coalescing rule: several changes in one save are one record with several `fields[]`.

### Who

- **Person:** the Auth0 token subject from `ClientPrincipal.Subject` (JWT `sub`, the `NameIdentifier` claim), resolved in the Api handler. No email, name or other profile data is stored (PII: the subject is an opaque id; mapping to a person stays in Auth0).
- **System:** a stable task name from the set below, plus the M2M `client_id` (the token's `azp` / `client_id` claim) where the call came from a machine token. A system actor has no `subject`.
- Staged-submission commits: the person is the committing curator.

### Stable task-name set (proposal for D11)

`IndexerEnrichment`, `IndexerParentIndexing`, `IndexerPodcastMerge`, `YouTubeThumbnailRecheck`, `YouTubeCategoriser`, `ParentMetadataRefresh`, `SocialPostTweet`, `SocialPostBluesky`, `SocialPostCatalogue`, `DiscoveryFunction`, `ApiInternalJob`, and console tools by project name (`Poster`, `IndexConsole`, `FilmSearchPusher`, `CategorisePodcastEpisodes`, `EnrichExistingEpisodes`, `EpisodeLanguageBackfill`, `FindDuplicateEpisodes`, `RemoveEpisodes`, `MergeTvShows`, ...). Implemented as a closed set of string constants (one static class), with a business-rules test that every host (Indexer functions, Discovery functions, each console `Program`) registers exactly one.

### Details: before/after diff policy (D7)

- Compare the loaded document to the document to be written, as JSON trees, ignoring the volatile members `_ts`, `_etag`, `_rid`, `_self`, `_attachments` and **`auditLog` itself**. Arrays of scalars are compared as whole values; arrays of objects (services, trailers, subjects) are recorded at the property level ("services changed"), not element-level.
- A value is stored inline (`b` / `a`) only when each side is a scalar of at most **256 characters**; otherwise `{ "f": "description", "changed": true }`. Names only, always, for descriptions, artwork URLs and any free text over the limit.
- **1 KB per record.** Fields are added in document order until the cap; the rest are dropped and `truncated` is set, with the number dropped in `more`.
- Never store: tokens, handles resolved from secrets, credentials, request headers, raw request bodies.
- Social-post flags and ids: `{ "f": "posted", "b": false, "a": true }` is fine; post ids are opaque and short.

## Write path (read-modify-write append)

The record is appended inside the repository layer, so a caller cannot skip it. One shared component (`PlayableWritePolicy`, name provisional) used by the four repositories: get the before-image, decide no-op, compute the diff, append the `AuditRecord`, prune to the cap, write. The playable and its record are one document, so the write is atomic (no outbox, no second container, no ordering problem).

Actor: an ambient `IAuditActorAccessor` (an `AsyncLocal` scope). The Api handler sets it from `ClientPrincipal`; each Function activity / console `Program` sets its task name at startup. Repositories never take the actor as a parameter, so no caller can pass the wrong one by omission (D5 for the unset case).

Per write path (which are blind, and what changes):

| Write path | Today | Change |
|------------|-------|--------|
| `EpisodeRepository.Save` | upsert after `GetEpisode` | **Not blind.** Reuse the before-image; append and prune on the in-memory document, then upsert. No extra read |
| `TvShowEpisodeRepository.Save`, `NewsReportRepository.Save`, `FilmRepository.Save` | **Blind upsert**, no before-image | **Blind, must change:** a blind upsert from a caller's in-memory object would overwrite the stored `auditLog` with whatever the caller loaded (possibly older, or null for a freshly built object). The save does a point read (`ReadItemAsync`), takes the stored `auditLog`, appends, prunes, upserts. Cost: one read per save (see Cost). The read also supplies the no-op comparison |
| `EpisodeRepository.TryReplace`, `FilmRepository.TryReplace`, TV / news patch helpers | ETag-guarded replace on a document already read | Not blind. Append on the document read for the ETag; the ETag guard prevents losing a concurrent record. The patch helpers that use `PatchOperation` must either become replace-with-ETag for the append, or add `Add /auditLog/-` plus a pruning `Remove` in the same patch (decide in the build slice; a patch has a 10-operation limit) |
| `EpisodeRepository.PatchGuests` | `PatchOperation.Set("/guests")` | Add `Add /auditLog/-` to the same patch (atomic with the guests change); prune by a follow-up only when the length exceeds the cap |

Caller-held `auditLog` is never trusted: the repository always sources the log from the stored document, and a caller's in-memory `AuditLog` is ignored on save (a test below). This is the one property that makes the blind saves safe.

Concurrency: blind upserts have no ETag, so two concurrent saves can still lose one record (last writer wins). Accepted, with "saves are ok": records are few and the lost-update window already exists for the playable fields today. Where the ETag is held (replace paths) it is honoured.

Full-entity saves stay for now. Replacing them with patch writes (so the record append becomes a single `Add` and no read is needed) is a **follow-up**, not part of this design's slices.

## Cap and prune (D3)

- After appending, if `auditLog.Count > cap`, remove the oldest records from the front. The cap value is the open item (recommended 50).
- Pruning is on write only; there is no daily trim job and no `ttl`. A playable that is never updated again keeps its log forever (bounded by the cap and the 1 KB record limit: at most cap x 1 KB).
- Coalesce the changes of one save into one record, so a pass that fixes several fields does not use several slots.

## Publication exclusion (MUST)

`auditLog` is **never published**. Every outward surface excludes it and each exclusion has a `BusinessRules/**` test whose `DisplayName` states the rule. Because the member now lives on the playable row, a projection that copies the model or the raw JSON would leak it; each surface is therefore checked, not assumed (the container design excluded it by construction; the embedded design cannot).

| Surface | Where (grounded or to confirm) | Test (DisplayName states the rule) |
|---------|--------------------------------|------------------------------------|
| DatabasePublisher public models | `Console-Apps/CultPodcasts.DatabasePublisher` (`Mapping`, `PublicModels`, `PublicDatabasePublisher.cs`) | "DatabasePublisher output for a playable with an auditLog contains no auditLog" in `CultPodcasts.DatabasePublisher.Tests` |
| PublishR2 | `Console-Apps/PublishR2` (`R2PublishProcessor.cs`) and the `ContentPublisher` library it uses | "PublishR2 JSON for a playable with an auditLog contains no auditLog" in `PublishR2.Tests` |
| Azure search projection | `CompactSearchRecord` (explicit projection) and the Azure pull-indexer data sources over the playable containers; the data-source definitions were not inspected | "a search record built from a playable with an auditLog has no auditLog". Also: the Azure indexer reads the raw Cosmos document, so the **index schema** must not gain an `auditLog` field; a test on the index definition asserts it |
| D1 search | `D1SearchDocuments.cs` (`Class-Libraries/RedditPodcastPoster.EntitySearchIndexer/D1Search/`) | "a D1 search document built from a playable with an auditLog has no auditLog" |
| Public / exported DTOs | `Api.Dtos` (`EpisodeDto`, `PublicEpisodeDto`, TV, news, film DTOs and the mappers in `Cloud/Api/Dtos/Mapping`, `Extensions/CatalogueDtoMapping.cs`) | "no exported DTO has an auditLog property", by reflection over `[ExportContract]` types, plus a mapper test per playable kind |
| Social posts, homepage and other projections that read playables | Not enumerated; the build slice greps every `ToDto` / projection that takes a playable | one reflection test: every type in `Api.Dtos` and the public/search/R2 model namespaces has no `auditLog` |

Backups are the one place the member **is** wanted (D6): CosmosDbDownloader dumps the playable containers, and the log goes with them.

A catch-all guard: a test serialises each playable kind with a non-empty `auditLog` through every public mapper above and fails if the property name `auditLog` appears anywhere in the output JSON.

## No-op writes (Jon's decision) and the trace

Rule: the single write path compares the document to save with the loaded document; **equal (after ignoring the volatile members, `auditLog` included) means no Cosmos write, no `_ts` bump, no record.** A save whose only difference is the record it would add is not a change: the record exists because a field changed, never the reverse. A test: "a save that changes only the auditLog does not write".

Mechanism per repository:

- `EpisodeRepository.Save`: the before-image is already read (`GetEpisode`); compare it, skip the upsert, and still evaluate the homepage-count and podcast latest-release side effects only if the stored state differs.
- TV episode, news report, film `Save`: the new point read (needed for the append anyway) is also the before-image, so the no-op comparison is free once the audit read is paid. Read ~1 RU per KB vs write ~5.5 RU per KB (rules of thumb, unverified): a skipped no-op saves about 4 RU per KB, and the read is paid on every save.
- ETag-guarded: compare against the document read for the ETag; on a no-op skip return the same success. A 412 on a real write is unchanged.
- `ParentMetadataVersion` is a real stored field, so it takes part in the comparison. A child is rewritten when the parent's `_ts` moved since the child last recorded it; if the parent write is itself skipped as a no-op, the parent's `_ts` does not move and the child is left alone.

### Trace of which paths can save an unchanged playable

Statically traced (file:line above). Measured volume and RU are not available without production reads, which this slice does not do (no production queries without Jon's typed approval). The measurement plan is a build-slice-0 probe: at the persistence layer count, per caller task, `saves`, `noopCandidates`, `requestCharge` summed, logged once per pass as a Warning `PlayableWriteProbe task='...' saves='N' noop='M' ru='R'` (read-only; cost-probe conventions).

| Path | Evidence | Can be a no-op? |
|------|----------|-----------------|
| `PodcastUpdater.cs:229` merged episodes | Existing episodes are saved after an in-place merge; a merge that finds nothing new still lists the episode | Likely, the main suspect |
| `PodcastUpdater.cs:214` enriched | `UpdatedEpisodes` is set when an enricher reported change, which can be a value re-written identically | Possible |
| `Indexer.cs:344` subjects / guests | Guarded by `Additions.Any() \|\| Removals.Any()` | Unlikely |
| `CatalogueParentsUpdater.cs:729,777,857` | Saves only `outcome.ChangedPlayables`; logs `changed=N` | Depends on how `ChangedPlayables` is computed; the probe settles it |
| `RecentYouTubeThumbnailRechecker.cs:227` | Applies the new image and saves; an unchanged image re-saves the same row | Possible |
| `YouTubeUrlCategoriser.cs:520` | Saves `current` after categorising | Possible |
| Parent-metadata refresh (`Playable.ApplyParentMetadata` family; `Episode.cs:207`, `NewsReport.cs:108,168`) | `ParentMetadataVersion` is the parent's `_ts`; a parent write bumps every child's version, so a no-op parent write cascades into a rewrite of every child | A parent no-op skip is the highest-leverage place. Out of the playable scope but listed so the build slices include it |
| `TweetPoster.cs:118,153`, `BlueskyPoster.cs:94` | Save after post; the flags change | No (a real change) |
| Console tools | On demand | Not hourly |
| Curator PATCH (`EpisodeUpdateService.cs:242`) | A form submit with unchanged fields | Yes, curator-visible (D10) |

Cosmos cost reduction: skipping no-ops is a standalone saving (it also cuts Azure pull-indexer and D1 reconcile work, which key off `_ts`). Add to `docs/post-migration/cost-analysis.md` once the probe has run: the measured no-op fraction and RU saved per day.

### Risks: callers that rely on `_ts` moving on a no-op

- **Azure AI Search pull indexers** use the Cosmos `_ts` high-water mark: with no-op skipping a playable is re-indexed only when it really changed. A playable "refreshed" today by a resave (including a forced re-index via `EpisodeServiceBackfill` / `HydrateEpisodePodcastProjections`) will no longer be re-indexed that way; the substitutes are the index-rebuild routes and the `FilmSearchPusher` bulk path (kept, AGENTS.md).
- **Every real update now also moves `_ts` through the appended record.** This is correct (the row did change) but means the search/D1 sync re-reads a row for a record-only difference only when a real field changed too; a record is never written alone, so there is no record-only `_ts` bump.
- **D1 search sync and reconcile** (`D1SearchCatalogue`, `D1SearchChangeFeed`, `D1SearchReconcile`): select playables by `Timestamp >= watermark` (for episodes also `Math.Max(episode.Timestamp, podcast.Timestamp)`). Same effect as above; the weekly reconcile sweep is the safety net.
- **`ParentMetadataVersion` cascade:** with the parent no-op skip the parent `_ts` stops moving on a no-op, so children stop being rewritten. No reliance on a no-op bump found.
- **Refresh-by-resave callers:** grep `Save(` callers whose only purpose is a refresh in the build slice; none identified beyond the backfill consoles.
- **Discovery results** use `_ts` for the overdue clock (`DiscoveryResultsRepository.cs:84,108`); not playables, out of scope.
- **Optimistic concurrency:** a skipped no-op leaves the ETag unchanged, so a concurrent writer is not spuriously rejected.

## "Last updated" semantics

- No log yet for a playable: show `_ts` as **"last written (inferred)"** (moves on system rewrites; never a curator edit time).
- From the first logged update: **"last updated" = the newest record's `at`** (the last element), never `_ts`. No separate stamp (D4): a list reads `auditLog[-1].at` from the row it already loads, with no extra query (a Cosmos SQL projection can read `ARRAY_SLICE(c.auditLog, -1)` for light list queries; unverified).

## Cost

No production data was read. Estimates are stated-assumption; the `PlayableWriteProbe` replaces them.

- **Infra:** nothing new. No container, no indexing policy, no RU provisioning, no backup entry. The container design's extra write per update (about 5 RU) is gone.
- **Write size:** a record is at most 1 KB, typically about 0.3 to 0.6 KB. The extra bytes ride in the playable write that happens anyway, about 5.5 RU per KB (rule of thumb), so about 2 to 5 RU extra per real update, and the document is larger by at most cap x 1 KB (50 KB at cap 50; typical a few records, a few KB).
- **Read size:** every read of a playable (point read or query that selects `*`) now carries the log. Bounded by the cap; at the expected few records it is small. Queries that project fields (counts, lists) do not read it. Where a heavy `SELECT *` over playables exists, project the fields instead of widening the read (build slice check).
- **Per-save read (the real cost):** the blind saves (TV, news, film) gain one point read (~1 RU per KB, about 2 to 4 RU for a 2 to 4 KB row) on every save, including skipped no-ops. Jon accepts full-entity saves; patch-based writes later remove this read. The no-op skip recovers the cost where a meaningful fraction of saves change nothing (the break-even is when about a fifth of saves are no-ops, from read cost / write cost; the probe measures it).
- **Storage:** bounded by the cap. Worst case at cap 50 is 50 KB per playable; with Jon's expectation of few records it is a small fraction of the playable data. No standing meter for a container, and the data is in the continuous backup already.
- **Compared with the container design:** it estimated about £0.02 to £2.11 per month of entry RU and storage plus a trim job; the embedded design has no entry RU of its own and no trim, adds RU only through bytes in the existing write and the per-save read on TV, news and film. Add the measured figures to `docs/post-migration/cost-analysis.md` (the cost note) after the probe; until then this note records the mechanism and the estimate method, not a bill figure. (Rates are not stated here: the old table's rates were recalled, not verified.)

## Read surface (D8, open)

- **Slice 3 (per-playable history):** `GET api/{kind}/{id}/audit?cursor=...` reads the playable and returns its `auditLog` newest first, paged (50). Scope: `curate`. A query (CQRS: no state change). A separate `[ExportContract]` DTO (`AuditRecordDto`) on its own route; the playable DTOs do not carry it.
- A curator view (website) shows who / when / what with `fields[]` where present. Out of scope for this repo's slice.
- **Cross-playable feed: not recommended.** Embedded records have no cross-document index; a feed needs a new projection, not in scope unless Jon wants it.

## Rollout slices (each is its own ticket; each PR closes its own ticket; none filed until Jon answers)

Deploy order across repos: **RPP, then Api, then website**. Each slice reaches Ready For Review alone.

0. **RPP: probe (read-only):** `PlayableWriteProbe` at the persistence layer: saves, no-op candidates and RU per task, Warning-level, stable prefix. No behaviour change. Depends on nothing.
1. **RPP: no-op skip (D9):** the shared compare-and-skip in the four repositories (and the parent writes that cascade through `ParentMetadataVersion`), with business-rules tests ("a save that changes nothing does not write and does not move _ts"). Depends on slice 0 for the measured fraction (not for the code). Re-check the risk list including a grep of refresh-by-resave callers.
2. **RPP: actor plumbing:** `IAuditActorAccessor`, the task-name constants, every host sets its actor, a test that every host registers one. Add a `ClientPrincipal` accessor for the M2M `azp` / `client_id` claim (only `Subject` and `HasScope` exist today) with a real-shaped M2M token test. Depends on nothing; can run beside slice 1.
3. **RPP: exclusion guards first:** the publication-exclusion tests and the `AuditLog` mapper/DTO guards, written against a model that already has the member (property added, never written). Lands **before** any writer so no release can publish a record. Depends on slice 2 only for the type name; add the empty member here.
4. **RPP: writer:** `AuditRecord`, `PlayableWritePolicy`, read-modify-write in the four repositories (blind saves gain the point read), cap and prune, move-carry next to `PostStateCarry.Carry`, behind a config flag (default off; absent = off, so it ships dark). Depends on slices 1, 2 and 3. Tests first (below). Add an ADR (0008 is taken by the open #1986 PR: use the next free number at write time) recording the signed decisions.
5. **Api: read endpoint + `ExportContract` DTO** for per-playable history (`AuditRecordDto`). Depends on slice 4 deployed. Deploy after RPP.
6. **Website: curator view.** Depends on slice 5 deployed (companion ticket, website repo). Deploy last.
7. **Later, not scheduled:** patch-based writes replacing full-entity saves (removes the per-save read); raise or drop the cap if the log proves more useful than expected.

No provisioning is needed for any slice (no container), so the provision latch (AGENTS.md) is not involved.

## Tests to write first (slices 3 and 4)

- A save that changes nothing does not write, does not move `_ts`, adds no record; a save whose only difference would be the record does not write.
- A curator PATCH appends exactly one record with the token subject; an Indexer enrichment appends one with the task name and no subject.
- An M2M token's `client_id` is recorded on a system record.
- A blind save (TV, news, film) with a caller-held stale or null `auditLog` keeps the stored log and appends to it.
- The array is pruned to the cap, oldest first; a record over 1 KB is truncated and flagged; a value over 256 chars is recorded by name only.
- Each publication surface in the matrix has no `auditLog` (one test per surface, DisplayName states the rule); no exported DTO has an `auditLog` property; the Azure index schema has no `auditLog` field.
- A move carries the log to the target and appends `moved-in`.
- A legacy playable (no log) serialises without an `auditLog` property; before its first update it reports "last written (inferred)"; after, the newest record time.

## Unverified in this note

- RU figures are rules of thumb, not measurements; no rates are asserted.
- Whether each of `ChangedPlayables`, `MergedEpisodes` and `UpdatedEpisodes` includes unchanged rows (static reading only; the probe settles it).
- The Cosmos serializer options honouring `JsonIgnore(WhenWritingNull)` on the split repositories; the PublishR2 / DatabasePublisher / `ContentPublisher` mappers (directories listed, mappers not read line by line) and whether they copy the model wholesale; the Azure pull-indexer data-source and index definitions (see [search-platform/sync-and-replication.md](search-platform/sync-and-replication.md)).
- Whether the TV / news patch helpers can combine the append and prune within the 10-operation patch limit.
- The exact list of console hosts and Function activities that write playables (the caller table is from a grep, not a proof of completeness).
