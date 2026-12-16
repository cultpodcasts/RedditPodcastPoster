# Backlog confirm: durable background job (#1668)

Parents: #1661 / #1656 / #1665 / #1666, PR #1667. Structure follows the podcast kind-transfer job (`ParentKindTransferJobs`, Cloud/Api/architecture.md "Podcast kind transfer").

## Problem

A cold-start backlog confirm (`POST podcast/index/{name}/backlog`) adds hundreds of brand-new episodes. Enriching them all inside one HTTP request exceeds Cloudflare's ~100 s proxy timeout or the 150 s `OnDemandBudget`; nothing is saved and a retry repeats the same unbounded set. Capping enrichment is not safe: historical episodes lie outside the hourly indexer's 2-day window and would stay unenriched.

## Design (decision: always 202)

The confirm **only accepts**. It never returns 200 with indexed episodes (CQRS).

| Step | Who | What |
| --- | --- | --- |
| Accept | `POST podcast/index/{name}/backlog` | Resolve podcast, refuse if a fresh job holds it (409 `indexingInProgress`), if `requirePreview` and no live hand-off refuse (409 `previewExpired`, answered synchronously from one header point read), retain the hand-off for 2 h, save a `Queued` job, enqueue message, return **202** `{ status, jobId, enqueuedUtc, resumedFromEpisode?, statusPath }`. |
| Work | queue function `PodcastBacklogConfirmQueue` (queue `podcast-backlog-confirm`) | Order the preview's episodes (newest first, then id), then per batch run one on-demand `Indexer.Index` with `PreviewedEpisodes = batch` (enrich added + merged only, save, subjects/guests), persist the offset, push the batch to search (best effort). |
| Query | `GET podcast/index/{name}/backlog/status` | Job read model: `Idle / Queued / Running / Completed / Failed`, `totalEpisodes`, `processedEpisodes`, `savedEpisodes`, `batchSize`, `failureReason`, UTC stamps. |

### Job document and container

`BacklogConfirmJob` in the dedicated `BacklogConfirmJobs` container (partition `/id`, `defaultTtl: -1`, setting `cosmosdb__BacklogConfirmJobsContainer`, defaults to `BacklogConfirmJobs` so code can ship before the setting). Id = `BacklogConfirmJob.IdFor(podcastId)` (xor with a fixed namespace), which is the `jobId`: **one job per podcast** (the latest replaces the last), which gives single-flight. Every write sets item `ttl` to 7 days (`BacklogConfirmJobStore.Save`), so each batch restarts the clock. An absent job is "no job" (`Idle`). The container is operational status: excluded from `CosmosDbDownloader` (reason in `CosmosContainerBackupCatalogue`), never in DatabasePublisher or search.

### Convergence rules

- **Batch-persisted, resumable.** `processedEpisodes` only advances after a batch is enriched and saved. A crash, host shutdown, queue redelivery or retry resumes at that offset.
- **Idempotent by episode id.** The merge matches what is stored and `episodeRepository.Save` upserts by id, so re-running a batch merges, never duplicates. A saved episode was enriched in the same run that saved it, so none is left unenriched.
- **Budget.** A batch cut by the on-demand budget (`TimedOut`, nothing saved) is retried at half the size; five consecutive failures stop the job `Failed` (progress kept).
- **Single-flight.** Enqueue refuses while a Queued/Running job wrote within 5 minutes. A worker claims the job (`workerId`), re-checks ownership before each batch, and a duplicate delivery against a fresh Running job does nothing. The per-batch `ParentIndexingLease` still serialises with the hourly indexer; a held lease stops the job `Failed` (resumable).
- **Stale = dead.** A Running job with no write for 7 minutes (longer than the 5 minute queue `visibilityTimeout`, so a redelivery lands on a fresh or an already-stale job, not the boundary) reads `Failed` ("worker stopped"); a Queued one "never started". Neither is written by the query.
- **Resume on retry.** A new confirm of the **same preview attempt** inherits `processedEpisodes` and `batchSize`; a different attempt starts at 0.
- **Preview hand-off preserved.** `IndexPreviewHandoffs` semantics are unchanged (10-minute life, one preview feeds one confirm, deleted on completion). New: `Peek` (header point read) and `Retain` (extend header and chunks, chunks first) so a job outlives the preview. `409 previewExpired` is returned at accept time; if the hand-off is gone when the worker runs (retention 2 h), the job fails with the previewExpired reason and re-previewing counts only what is still missing.
- **Direct confirm (no preview).** Discovers inside the job via one `Preview` walk (kept as a hand-off), then batches. A podcast that is not auto-indexed gets the old enrich-only run.

### Stable log prefixes

`BacklogConfirmAccepted`, `BacklogConfirmAlreadyRunning`, `BacklogConfirmBatchPersisted`, `BacklogConfirmBatchFailed`, `BacklogConfirmJobFailed`, `BacklogConfirmJobCompleted`, `BacklogConfirmJobSuperseded`, `BacklogConfirmSearchPushFailed`; existing `IndexerPreviewHandoff*` prefixes unchanged.

## Breaking contract and release train

`POST .../backlog` changes from `200 IndexPodcastResponse` (or 504 TimedOut) to **`202 IndexPodcastBacklogAcceptedResponse`**. The Api Worker proxy and the website client still expect the old body. Deploy order **RPP -> Api -> website**; do not ship RPP alone to production while the website still binds the old response. DTOs are `[ExportContract]`, so `@cultpodcasts` contracts regenerate (new `IndexPodcastBacklogAcceptedResponse`, `IndexPodcastBacklogJobStatusResponse`). Companion work (Api Worker route + proxy of the new GET; website confirm -> 202 -> poll status) is tracked outside this repo.

## TEMPORARY `Prefer: respond-async` sync shim (#1842, removal ticket #1858)

Removal ticket: [#1858](https://github.com/cultpodcasts/RedditPodcastPoster/issues/1858). Part of #1668. Exists only so the existing Api Worker proxy and website, which still bind the old synchronous 200, keep working between the RPP deploy and their own 202 + poll slices.

**Removal condition:** delete the shim (`PodcastBacklogConfirmSyncShim`, `IPodcastBacklogConfirmSyncShim`, `BacklogConfirmSyncShimOptions` / `BacklogConfirmSyncShimRules`, `PreferHeader`, the `PreferRespondAsync` request flag, the handler branch, its tests and this section) once the Api Worker ([Api#388](https://github.com/cultpodcasts/Api/issues/388)) **and** the website ([website#779](https://github.com/cultpodcasts/website/issues/779)) are both deployed on the 202 + poll flow and send `Prefer: respond-async`, and App Insights shows no `BacklogConfirmSyncShim: running inline` lines (callers that send the header never log under the prefix).

### Behaviour

| Request | Answer |
| --- | --- |
| `Prefer: respond-async` | 202 + job id, exactly as above |
| no header, live preview of at most `MaxEpisodes` (default 25) | runs inline, **200 `IndexPodcastResponse`** (the pre-#1668 body; a command outcome, no read model) |
| no header, preview larger than `MaxEpisodes` | 202 |
| no header, no live preview (direct confirm) | 202: the size is unknown and a cold catalogue walk cannot be bounded |
| confirm of a preview whose hand-off expired | 409 `previewExpired`, unchanged |
| a fresh job holds the podcast, or the inline run finds the lease held | 409 `indexingInProgress`, unchanged |
| unknown podcast / not indexable | 404 / 400, unchanged |
| shim off (`backlogConfirmSyncShim__Enabled=false`) | always 202 |

### Design decisions

- **Bounded work, not wall-clock.** The inline path runs only against a live preview whose header (`Peek`, one point read) holds at most `MaxEpisodes` episodes, and it always *requires* the hand-off (`RequireBacklogPreviewHandoff`), so normally it never walks the catalogue (edge: a podcast no longer auto-indexed at confirm time makes `Indexer.Index` skip the hand-off and enrich the stored backlog). 25 is half the job's `InitialBatchSize` (50), which can itself hit the budget, so it keeps the work small. The time limit is still the on-demand budget (150 s default and maximum, +15 s abandon grace, +30 s drain), which **can outlast Cloudflare's ~100 s proxy timeout**: the client may give up while the run continues. `Index(Guid, ...)` takes no cancellation token, so a disconnect does not cancel the run (the lease is still released by `await using`).
- **No job document, no lease of its own.** `Indexer.Index` takes the per-podcast `ParentIndexingLease` for the call and releases it (`await using`) on success, failure and timeout, so the inline path adds no state that could be orphaned. A fresh Queued/Running job makes the shim step aside to the unchanged 409, and an inline run that finds the lease held answers 409.
- **Check-then-act window.** The job lookup and hand-off peek happen before the lease is taken, so a concurrent enqueue can create a job that later ends `Failed` (lease held, or preview expired). The lease prevents two writers and the work is idempotent by episode id, so that job is resumable and nothing is duplicated.
- **Budget cut-off falls back to the job.** An inline run cut off by the on-demand budget keeps the hand-off and may have saved a partial merge; the shim steps aside to the accept path (202 + job) instead of the old 504, and the job is idempotent so it merges rather than duplicates.
- **A saved inline run is idempotent** like the job: it merges by episode id, so a retry never duplicates. The search push is best effort (a failure leaves `searchIndexerState` Unknown, as the job does) rather than a 500 over saved episodes.
- **Everything the shim cannot answer exactly as before returns to the job path**: the shim only ever *adds* the old small synchronous 200; it changes no 202/409/400/404.
- **Contracts.** The 200 body is the existing `[ExportContract]` `IndexPodcastResponse` (still exported for `POST podcast/index/{name}`), so no DTO is added or changed and the generated `@cultpodcasts` contracts package is unchanged by this shim. Consequently the 0.3.0 contracts line (PR #1857) needs nothing for it.
- **Prefer parsing.** RFC 7240: any `Prefer` value listing `respond-async` (case-insensitive, among comma-separated preferences, parameters allowed) opts into 202.

### Configuration

| Key (app setting) | Default | Meaning |
| --- | --- | --- |
| `backlogConfirmSyncShim__Enabled` | `true` | `false` disables the shim entirely (always 202) |
| `backlogConfirmSyncShim__MaxEpisodes` | `25` | largest kept preview confirmed inline (inclusive); non-positive means the default |

### Tracking

Shim lines start with the single stable prefix `BacklogConfirmSyncShim:` (Warning): `running inline`, `stepping aside ... reason=...` (only for callers without the header: no-live-preview, over-threshold, job-in-progress, ...), `inline run failed`, `search push failed`. Callers that send `Prefer: respond-async`, and a disabled shim, log only at Debug under `BacklogConfirmAsyncPath`, never under the prefix. App Insights: `traces | where message startswith "BacklogConfirmSyncShim: running inline"` counts old synchronous callers still served; zero means the shim can go.

## Operators

Provision the `BacklogConfirmJobs` container (`Infrastructure/cosmos-db.bicep`) and app setting `cosmosdb__BacklogConfirmJobsContainer` (`functions.bicep`) with the Api deploy. The Api needs the existing Storage Queue permissions for the new queue `podcast-backlog-confirm` (created on first enqueue). `host.json` queue settings (5 min visibility, `maxDequeueCount` 3, batch 1) apply.
