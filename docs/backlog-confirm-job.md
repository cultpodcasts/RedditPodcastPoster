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

## Synchronous shim (removed)

The temporary `Prefer: respond-async` shim of #1842 was removed in #1858 (Jon, 24 Dec 2026). The route always answers 202 with a job id; a `Prefer` header is ignored. A caller that still expects the old 200 body (for example a browser tab opened before the website changed) gets 202 and may show no result, but the job still runs.

## Operators

Provision the `BacklogConfirmJobs` container (`Infrastructure/cosmos-db.bicep`) and app setting `cosmosdb__BacklogConfirmJobsContainer` (`functions.bicep`) with the Api deploy. The Api needs the existing Storage Queue permissions for the new queue `podcast-backlog-confirm` (created on first enqueue). `host.json` queue settings (5 min visibility, `maxDequeueCount` 3, batch 1) apply.
