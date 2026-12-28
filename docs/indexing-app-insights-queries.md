# Indexing diagnostics — App Insights / Log Analytics KQL

Operational query reference for diagnosing scheduled indexing failures on **`indexer-infra`**, especially YouTube-enabled hours (`hour % 3 == 0`; batches 3–4 at **03 / 09 / 15 / 21 UTC**) and the **Jakub Jahl** case study.

**Related:** [indexing-investigation-jun2026.md](../indexing-investigation-jun2026.md) — full decision tree, Cosmos checks, deploy notes.

| Field | Value |
|-------|-------|
| Log Analytics workspace | `loganalytics-infra` |
| Workspace ID | `2b1c62ee-689f-422a-816b-be1605ae88fa` |
| Function app / role | `indexer-infra` (`AppRoleName` / `cloud_RoleName`) |
| App Insights resource | `ai-infra` (RG `AutomatedInfra`) |
| App Insights application ID | `9005e913-7271-45e9-8358-4b3177d0b56d` |
| Example indexer pass `operation_Id` | `5289449922f7727fbc0d998274a780a9` (batch 4, 2026-06-19 ~18:00 UTC) |
| Jakub Jahl podcast ID | `8a0c0f4e-79e0-4d87-bcd5-2156fc0d2f9e` |

---

## Prerequisites

```powershell
az login
az account set --subscription "Cultpodcasts"   # a6b8f1a2-6163-41bc-aa6d-e33928939a6e
```

### az CLI — Log Analytics workspace (preferred for this repo)

```powershell
$workspaceId = "2b1c62ee-689f-422a-816b-be1605ae88fa"

$query = @'
AppTraces
| where TimeGenerated > ago(24h)
| where AppRoleName == "indexer-infra"
| where Message has "RunHourly"
| project TimeGenerated, Message
| order by TimeGenerated desc
| take 20
'@

az monitor log-analytics query `
  -w $workspaceId `
  --analytics-query $query `
  -o json
```

Single-line variant:

```powershell
az monitor log-analytics query -w 2b1c62ee-689f-422a-816b-be1605ae88fa --analytics-query "AppTraces | where TimeGenerated > ago(24h) | where AppRoleName == 'indexer-infra' | where Message has 'RunHourly' | project TimeGenerated, Message | take 10"
```

### az CLI — Application Insights (classic table names)

```powershell
$appId = "9005e913-7271-45e9-8358-4b3177d0b56d"

az monitor app-insights query `
  --app $appId `
  --analytics-query "traces | where timestamp > ago(24h) | where cloud_RoleName == 'indexer-infra' | take 10" `
  --offset 24h `
  -o json
```

### Table / column cheat sheet

| Log Analytics workspace | Application Insights (classic) |
|-------------------------|--------------------------------|
| `AppTraces` | `traces` |
| `TimeGenerated` | `timestamp` |
| `Message` | `message` |
| `AppRoleName` | `cloud_RoleName` |
| `OperationId` | `operation_Id` |
| `SeverityLevel` (3 = Warning) | `severityLevel` (2 = Warning) |

**Production note:** `RedditPodcastPoster` namespaces log at **Warning** in production for cost control. Diagnostic logs added for indexing investigation are **Warning-level** and queryable without lowering filters. Older Information-level strings (`BuildIndexerKeyRing`, `Indexer pass N indexing-context`) may be absent in live telemetry.

---

## Execution audit guardrails (agents — HARD)

**Do not claim a run "did not start" from `AppTraces` alone.** Durable execution is proven by **`AppRequests`** (`orchestration:HourlyOrchestration`, `activity:Indexer`, …). Jul 2026: 9 PM UK hourly showed full orchestration in App Insights requests while Log Analytics `AppTraces` had only host startups — wrong trace-only audits caused false "missed run" reports.

**Required before verdict:**

```kusto
AppRequests
| where TimeGenerated between (datetime(<start>) .. datetime(<end>))
| where AppRoleName == "indexer-infra"
| where Name startswith "orchestration:HourlyOrchestration"
    or Name startswith "create_orchestration:HourlyOrchestration"
    or Name == "activity:Indexer"
    or Name == "activity:Bluesky"
| project TimeGenerated, Name, Success, DurationMs, OperationId
| order by TimeGenerated asc
```

| Outcome | When to say it |
|---------|----------------|
| **Succeeded** | `orchestration:HourlyOrchestration` + activities, `Success == true` |
| **Failed** | Request exists with `Success == false` |
| **Unconfirmed** | Empty `AppRequests`, slot <30 min — ingestion lag; retry |
| **Likely missed** | Empty `AppRequests` >30 min after slot, no portal E2E transaction |

Cursor rule: [`.cursor/rules/production-execution-truth.mdc`](../.cursor/rules/production-execution-truth.mdc) (`alwaysApply: true`).

### Automated miss alert (infra)

Bicep scheduled query rule **`functions-hourly-apprequests-miss-alert-${suffix}`** (`Indexer hourly AppRequests miss` in [`Infrastructure/functions.bicep`](../Infrastructure/functions.bicep)):

- **Table:** `AppRequests` on `loganalytics-${suffix}` (not AppTraces alone).
- **Role:** `AppRoleName == "indexer-${suffix}"` (prod: `indexer-infra`).
- **Success signals:** `orchestration:HourlyOrchestration` or `activity:Indexer` with `Success == true`.
- **Window:** previous full UTC hour `[H-1:00, H:00)`; judged only when `minute(now()) >= 20` so the ~`:03` timer + pipeline + ingestion can finish (~10–15 min grace after hour start).
- **Cadence:** evaluate every **15 min**, query window **2h** (covers the prior hour when evaluating late in the current hour).
- **Action group:** `functions-alerts-${suffix}` (same as OOM / host-drain / failed-execution alerts; optional `alertEmailAddress` + Owner role receivers).

---

## Warning-level diagnostic log catalog

Deployed or pending (diagnostic logging work — `HourlyOrchestration`, `OrchestrationTrigger`, `Indexer`, `IndexIdProvider`, `PodcastsUpdater`, `YouTubeEpisodeRetrievalHandler`):

| Message prefix | Emitted by | Use |
|----------------|------------|-----|
| `OrchestrationTrigger RunHourly initiated` | `OrchestrationTrigger` | Timer fired at top of hour |
| `OrchestrationTrigger hourly-scheduled` | `OrchestrationTrigger` | Durable instance scheduled (`trigger`, `hour-utc`, `instance-id`) |
| `RunHourly skipped. 'HourlyOrchestration' already has a run` | `OrchestrationTrigger` | The hour already has a run (`Reason`) — hourly skipped |
| `HourlyOrchestration pass-selection` | `HourlyOrchestration` | `first-pass`, `last-pass`, `youtube-enabled-hour` |
| `HourlyOrchestration parallel-passes=` | `HourlyOrchestration` | Soak switch (#1560): `parallel-passes`, `mode` (`Off`/`OddHours`/`All`), `reason` (empty, or `youtube-hour` when YouTube quota flush forces sequential), `hour-utc` |
| `HourlyOrchestration indexer-operation-ids` | `HourlyOrchestration` | Maps pass 1–4 → `operation_Id` for deep-dive |
| `HourlyOrchestration indexer-pass-complete` | `HourlyOrchestration` | Per-pass rollup: `success`, `skip-youtube`, `youtube-error` |
| `HourlyOrchestration batch-4-rollup` | `HourlyOrchestration` | Batch 4 only — same fields as pass-complete |
| `IndexerPassStart` / `IndexerPassComplete` | `Indexer` activity | Pass start/end with `operation-id`, YouTube flags |
| `IndexerCostProbe.Update` | `Indexer` activity | `update-ms` for batch duration |
| `IndexIdProvider batch-4-summary` | `IndexIdProvider` | Podcast count in batch 4 |
| `YouTubeDiscoveryPath` | `YouTubeEpisodeRetrievalHandler` | Warning when YouTube-authority; Info otherwise |
| `YouTubeAuthorityPodcastAudit` | `PodcastsUpdater` | Per YouTube-authority podcast |
| `IndexerPodcastStage` | `PodcastIndexingStageLog` (via `PodcastsUpdater`) | **Information by default (not shipped).** One line at the start of each stage of a podcast's update (`start`, `cosmos-read-episodes`, `discover-youtube` / `-spotify` / `-apple`, `youtube-playlist-page`, `youtube-videos-list`, `youtube-thumbnail`, `merge`, `cosmos-read-platform-identified`, `enrich`, `save-episodes`, `save-podcast`, `complete`) with `podcast-id`, `podcast-name`, `detail`, `elapsed-ms`, `previous-stage`, `previous-stage-ms`, `traced`, `slow-previous-stage`. **Warning** (shipped) when the podcast is on `indexerStageLog:WarningPodcastIds` (every line, so the last start line before a stall names the hung call) or the previous stage took ≥ `indexerStageLog:SlowStageWarningSeconds` (default 10) |
| `IndexerPodcastBudgetExceeded` | `PodcastsUpdater` | **Error** — a podcast's update hit `podcastUpdateBudget:PerPodcastBudgetSeconds` (default 60; × `ExpensivePassBudgetMultiplier`, default 3, on a pass that allows expensive queries); names the `stage` it was in; `expensive-pass`; `abandoned='True'` when the call ignored cancellation and was left behind after `AbandonGraceSeconds`; `consecutive-cuts` (per host process, reset on a completed update). The loop continues with the next podcast |
| `IndexerPodcastAbandonedCompleted` | `PodcastsUpdater` | Warning — an abandoned update finally finished in the background: `status` (RanToCompletion / Faulted / Canceled), `last-stage`, `elapsed-ms`, `error-type` |
| `IndexerCatalogueParentBudgetExceeded` | `CatalogueParentsUpdater` | **Error** — a migrated TV show's or news organisation's index hit the same `podcastUpdateBudget` budget as podcasts (hourly pass), or the curator on-demand budget `podcastUpdateBudget:OnDemandBudgetSeconds` (default and maximum 150, independent of the hourly settings; the API then answers 504 `{ reason: "TimedOut" }`). Fields: `kind` (TvShow / NewsOrganisation), `parent-id`, `parent-name`, `stage`, `detail`, `elapsed-ms`, `budget-seconds`, `expensive-pass`, `abandoned`, `consecutive-cuts`. Nothing more is written for that parent; the loop continues. Its stage lines are `IndexerPodcastStage` with the parent id in `podcast-id` (`start` detail `catalogue-parent-kind=…`, `cosmos-read-playables`, `discover-episodes`, `merge`, `sibling-podcast-check`, `filter`, `save-playables`, `patch-parent`, `complete`) |
| `IndexerCatalogueParentSourcePodcastExists` | `CatalogueParentsUpdater` | Warning — an auto-indexed TV show or news organisation was skipped because the podcast it was migrated from (same id) still exists and is itself indexed by the podcast pass (not removed, auto-indexed): a kind transfer stopped after writing the parent. A removed or non-auto-indexed same-id podcast does not defer the parent. The podcast stays the indexed source until the move is re-run or rolled back. Fields: `kind`, `parent-id`, `parent-name` |
| `IndexerCatalogueParentAbandonedCompleted` | `CatalogueParentsUpdater` | Warning — an abandoned parent index finally finished in the background: `kind`, `parent-id`, `status`, `last-stage`, `elapsed-ms`, `error-type` |
| `IndexerCatalogueParentAbandonedOutlivesRequest` | `CatalogueParentsUpdater` | Warning — a curator on-demand index answered (504 TimedOut) while its abandoned update was still running after the bounded drain (`podcastUpdateBudget:OnDemandAbandonDrainSeconds`, default and maximum 30, after a grace capped at 15). The update may then fail once the request's DI scope is disposed. Fields: `kind`, `parent-id`, `parent-name`, `drain-seconds` |
| `YouTubeThumbnailProbeTimeout` | `YouTubeThumbnailResolver` | Warning — a thumbnail probe hit the 15 s client timeout; the API-listed tier was kept (`action='kept-api-candidate'`) instead of storing a lower tier |
| `HourlyOrchestration indexer-pass-failed` | `HourlyOrchestration` | **Error** — an Indexer activity failed; the run continued with the remaining passes, Categoriser, the thumbnail re-check (YouTube flagged errored) and Publisher. A `posting-skipped` Warning follows: Poster, Tweet and Bluesky do not run (unchanged posting behaviour). The instance then ends Failed (`IndexerPassesFailedException`) |
| `YouTubeAuthorityIndexingAudit` | `PodcastsUpdater` | Batch-level YouTube-authority summary |
| `Spotify enrich miss:` | `SpotifyEpisodeEnricher` | Warning — no Spotify candidate matched, with rejection context |
| `Spotify episode not available in market:` | `SpotifyNonPlayableSkipLogger` | **Error** — dropped; Spotify returned `restrictions.reason=market` |
| `Skipping Spotify episode` | `SpotifyNonPlayableSkipLogger` | Warning — dropped; non-playable for a reason other than market |
| `Spotify episode returned despite market:` | `SpotifyEpisodeResolver` (`LogReturnedDespiteMarket`) | Warning — kept, not a skip: a direct episode-id lookup, a show-listing item (`SpotifyPodcastEpisodesProvider`) or a catalogue match (`SpotifyEpisodeResolver`) that is non-playable with `reason=market` (age-restricted episodes, #1795). Volume: one Warning per age-restricted episode per listing run |
| `Spotify pagination circuit-breaker tripped:` | Spotify paginators | **Error** — a bounded catalogue walk hit `MaxPages` / `MaxWalkBackPages`; in-window episodes may be missing |
| `Spotify expensive-query flag flipped:` | `SpotifyExpensiveQueryFlag` | Warning — conclusive catalogue-order probe changed `SpotifyEpisodesQueryIsExpensive` |
| `YouTube expensive-query flag flipped:` | `YouTubeExpensiveQueryFlag` | Warning — conclusive playlist-order probe changed `YouTubePlaylistQueryIsExpensive` |
| `YouTube playlist id changed:` | `YouTubePlaylistIdChange` | Warning — stored `youTubePlaylistId` changed (API curator / URL submit); re-check Arbitrary / expensive order |
| `YouTube arbitrary-playlist walk circuit-breaker tripped:` | `ArbitraryYouTubePlaylistWalk` / `YouTubePlaylistService` | **Error** — Arbitrary playlist walk hit `MaxPages`; in-window episodes may be missing — reclassify or shrink the playlist |
| `YouTubeThumbnailRecheck summary.` | `Indexer.Activities.YouTubeThumbnailRecheck` | Information - one per run: `duration-ms`, `candidates`, `eligible`, `probed`, `still-usable`, `replaced`, `unresolved`, `failed`, `deferred`, `cursor-episode-id`, `cursor-release` ([youtube-thumbnails.md](youtube-thumbnails.md)). Replaces the former Warning `YouTubeThumbnailRecheck complete.` |
| `YouTubeThumbnailRecheck probe failed.` | `RecentYouTubeThumbnailRechecker` | Warning - stored-image probe timed out (`ProbeTimeoutSeconds`) or errored; counted `failed`, never re-resolved |
| `Episode merge tie-broken:` | `EpisodeMerger` (`RedditPodcastPoster.PodcastServices.Merging`, raised to Information) | Information - several stored episodes matched; winner plus every candidate score |
| `Episode merge single heuristic match rejected:` | `EpisodeMerger` (`RedditPodcastPoster.PodcastServices.Merging`) | Warning - a single fuzzy-title/release+duration match scored below `episodeMergeTieBreak:SingleHeuristicMinScore`; incoming added as new, with `score` |
| `YouTubeThumbnailRecheck replaced withdrawn image.` | `RecentYouTubeThumbnailRechecker` | Warning — stored `maxresdefault`/`hq720` withdrawn by YouTube; `old-image` → `new-image` saved |
| `YouTubeThumbnailRecheck kept withdrawn image` | `RecentYouTubeThumbnailRechecker` | Warning — withdrawn but no usable replacement; stored image kept (never cleared) |
| `YouTubeThumbnailRecheck skipped` | `RecentYouTubeThumbnailRechecker` | Warning — YouTube resolving unavailable this run (non-YouTube hour, quota, or error) |

Design reference for order modes, caps, and flag lifecycle: [catalogue-pagination.md](catalogue-pagination.md).

Jakub Jahl is **usually not** YouTube-authority (Spotify/Apple discovery). For Jakub, prefer `Batch 4:` membership, podcast name logs, and `YouTubeDiscoveryPath` at Info level.

---

## 1. Quick start — verify YouTube-enabled upper-batch run fired

YouTube-enabled scheduled indexing for **batch 4** runs when **passes 3–4** execute at **03 / 09 / 15 / 21 UTC** (`hour % 3 == 0` and odd hour). Lower batches (1–2) get YouTube at **00 / 06 / 12 / 18 UTC**.

### A. Timer + orchestration scheduled (last 24h)

**Log Analytics:**

```kusto
AppTraces
| where TimeGenerated > ago(24h)
| where AppRoleName == "indexer-infra"
| where Message has "OrchestrationTrigger RunHourly initiated"
    or Message has "OrchestrationTrigger hourly-scheduled"
    or Message has "HourlyOrchestration.RunAsync initiated"
| extend hourUtc = hourofday(TimeGenerated)
| project TimeGenerated, hourUtc, Message
| order by TimeGenerated desc
```

**Application Insights:**

```kusto
traces
| where timestamp > ago(24h)
| where cloud_RoleName == "indexer-infra"
| where message has "RunHourly initiated"
    or message has "hourly-scheduled"
    or message has "HourlyOrchestration.RunAsync initiated"
| extend hourUtc = hourofday(timestamp)
| project timestamp, hourUtc, message
| order by timestamp desc
```

### B. Pass selection at upper-batch YouTube hours (03 / 09 / 15 / 21)

```kusto
AppTraces
| where TimeGenerated > ago(48h)
| where AppRoleName == "indexer-infra"
| where Message has "HourlyOrchestration pass-selection"
| extend hourUtc = toint(extract(@"hour-utc='(\d+)'", 1, Message))
| extend firstPass = extract(@"first-pass='(\d+)'", 1, Message)
| extend lastPass = extract(@"last-pass='(\d+)'", 1, Message)
| extend youtubeEnabled = extract(@"youtube-enabled-hour='(True|False)'", 1, Message)
| where hourUtc in (3, 9, 15, 21)
| project TimeGenerated, hourUtc, firstPass, lastPass, youtubeEnabled, Message
| order by TimeGenerated desc
```

**Expect at 03/09/15/21:** `first-pass='3'`, `last-pass='4'`, `youtube-enabled-hour='True'`.  
**Expect at 00/06/12/18:** `first-pass='1'`, `last-pass='2'`, `youtube-enabled-hour='True'`.

Legacy fallback (if Warning logs not yet deployed):

```kusto
traces
| where timestamp > ago(48h)
| where cloud_RoleName == "indexer-infra"
| where message has "Selected indexer passes 3-4"
| where hourofday(timestamp) in (3, 9, 15, 21)
| project timestamp, message
| order by timestamp desc
```

### C. Daily count — orchestrations per hour (miss detection)

```kusto
traces
| where timestamp > ago(7d)
| where cloud_RoleName == "indexer-infra"
| where message has "HourlyOrchestration.RunAsync initiated"
| extend hour = hourofday(timestamp)
| summarize count() by bin(timestamp, 1d), hour
| order by timestamp desc, hour asc
```

Expect **one** `HourlyOrchestration` per UTC hour (24/day). Gaps at 06 or 18 → check section 5 (timer / catch-up / cold start).

### D. Narrow time window (example: 2026-06-19 18:00 UTC)

```kusto
AppTraces
| where TimeGenerated between (datetime(2026-06-19T17:58:00Z) .. datetime(2026-06-19T18:05:00Z))
| where AppRoleName == "indexer-infra"
| where Message has "RunHourly"
    or Message has "pass-selection"
    or Message has "Selected indexer passes 3-4"
    or Message has "batch-4-rollup"
| project TimeGenerated, Message
| order by TimeGenerated asc
```

---

## 2. Single operation deep-dive (`operation_Id`)

Each indexer pass gets a durable `operation_Id`. Example **batch 4 pass** from 2026-06-19 ~18:00 UTC:

`5289449922f7727fbc0d998274a780a9`

### A. Resolve pass operation IDs from orchestration (new Warning logs)

```kusto
AppTraces
| where TimeGenerated between (datetime(2026-06-19T17:58:00Z) .. datetime(2026-06-19T18:30:00Z))
| where AppRoleName == "indexer-infra"
| where Message has "HourlyOrchestration indexer-operation-ids"
| project TimeGenerated, Message
```

Parse: `pass-4='{operation_Id}'`.

### B. All telemetry for one `operation_Id`

**Log Analytics:**

```kusto
let op = "5289449922f7727fbc0d998274a780a9";
union AppTraces, AppRequests, AppDependencies, AppExceptions
| where OperationId == op
| project TimeGenerated, ItemType, SeverityLevel, Message = coalesce(Message, Name), ResultCode, DurationMs
| order by TimeGenerated asc
```

**Application Insights:**

```kusto
let op = "5289449922f7727fbc0d998274a780a9";
union traces, requests, dependencies, exceptions
| where operation_Id == op
| project timestamp, itemType, severityLevel, message = coalesce(message, name), resultCode, duration
| order by timestamp asc
```

### C. Warning diagnostics only (indexer pass timeline)

```kusto
let op = "5289449922f7727fbc0d998274a780a9";
AppTraces
| where OperationId == op
| where SeverityLevel >= 3
    or Message has "IndexerPass"
    or Message has "IndexerCostProbe"
    or Message has "YouTubeDiscoveryPath"
    or Message has "YouTubeAuthority"
    or Message has "BuildIndexerKeyRing"
    or Message has "Rotate indexer"
    or Message has "quota"
    or Message has "Jakub"
    or Message has "8a0c0f4e"
| project TimeGenerated, SeverityLevel, Message
| order by TimeGenerated asc
```

### D. Pass 4 rollup vs activity logs

```kusto
let op = "5289449922f7727fbc0d998274a780a9";
AppTraces
| where TimeGenerated between (datetime(2026-06-19T17:58:00Z) .. datetime(2026-06-19T18:30:00Z))
| where AppRoleName == "indexer-infra"
| where Message has op
    or Message has "batch-4-rollup"
    or Message has "IndexerPassComplete"
| where Message has "pass='4'" or Message has "pass-4" or Message has op
| project TimeGenerated, Message
| order by TimeGenerated asc
```

**Healthy pass 4 at 18:00 UTC:** `IndexerPassStart` with `skip-youtube='False'`, `IndexerPassComplete` with `success='True'`, `batch-4-rollup` with `skip-youtube='False'`, `youtube-error='False'`.

---

## 3. Batch 4 / Jakub

### A. Batch 4 membership (podcast in pool)

```kusto
let podcastId = "8a0c0f4e-79e0-4d87-bcd5-2156fc0d2f9e";
AppTraces
| where TimeGenerated > ago(7d)
| where AppRoleName == "indexer-infra"
| where Message has "Batch 4:" and Message has podcastId
| project TimeGenerated, Message
| order by TimeGenerated desc
| take 5
```

### B. Batch 4 rollup (new Warning log)

```kusto
AppTraces
| where TimeGenerated > ago(48h)
| where AppRoleName == "indexer-infra"
| where Message has "HourlyOrchestration batch-4-rollup"
| extend hourUtc = toint(extract(@"hour-utc='(\d+)'", 1, Message))
| extend success = extract(@"success='(True|False)'", 1, Message)
| extend skipYouTube = extract(@"skip-youtube='(True|False)'", 1, Message)
| extend youtubeError = extract(@"youtube-error='(True|False)'", 1, Message)
| extend operationId = extract(@"operation-id='([^']+)'", 1, Message)
| project TimeGenerated, hourUtc, success, skipYouTube, youtubeError, operationId, Message
| order by TimeGenerated desc
```

### C. Jakub — broad pass-4 window search

Czech characters can break `has` filters; use podcast ID and partial name:

```kusto
AppTraces
| where TimeGenerated between (datetime(2026-06-19T18:00:00Z) .. datetime(2026-06-19T18:02:00Z))
| where AppRoleName == "indexer-infra"
| where Message has "8a0c0f4e"
    or Message has "Jakub"
    or Message has "Batch 4"
    or Message has "pass 4"
    or Message has "youTubeRefreshed"
    or Message has "skip-youtube"
    or Message has "BuildIndexerKeyRing"
    or Message has "Rotate indexer"
    or Message has "RunAsync Completed. Pass: 4"
| project TimeGenerated, OperationId, Message
| order by TimeGenerated asc
```

### D. `YouTubeDiscoveryPath` (YouTube-authority podcasts)

Warning level when `DependsOnYouTubeForEpisodeDiscovery()` is true:

```kusto
AppTraces
| where TimeGenerated > ago(48h)
| where AppRoleName == "indexer-infra"
| where Message has "YouTubeDiscoveryPath"
| extend podcastId = extract(@"podcast-id='([^']+)'", 1, Message)
| extend path = extract(@"path='([^']+)'", 1, Message)
| extend skipYouTube = extract(@"skip-youtube='(True|False)'", 1, Message)
| project TimeGenerated, podcastId, path, skipYouTube, Message
| order by TimeGenerated desc
```

For Jakub (non-authority), same string may appear at **Info** — query without `SeverityLevel` filter or use podcast ID:

```kusto
AppTraces
| where TimeGenerated > ago(48h)
| where Message has "YouTubeDiscoveryPath"
| where Message has "8a0c0f4e"
| project TimeGenerated, Message
| order by TimeGenerated desc
```

### E. `YouTubeAuthorityPodcastAudit` (authority pool only)

```kusto
AppTraces
| where TimeGenerated > ago(7d)
| where Message has "YouTubeAuthorityPodcastAudit"
| where Message has "8a0c0f4e-79e0-4d87-bcd5-2156fc0d2f9e"
| project TimeGenerated, Message
| order by TimeGenerated desc
```

```kusto
AppTraces
| where TimeGenerated > ago(24h)
| where Message has "YouTubeAuthorityIndexingAudit"
| project TimeGenerated, Message
| order by TimeGenerated asc
```

### F. Indexer pass 4 context (legacy Information log)

```kusto
traces
| where timestamp > ago(48h)
| where cloud_RoleName == "indexer-infra"
| where message has "Indexer pass 4 indexing-context"
| extend bypassYouTube = extract(@"bypass-youtube: '(True|False)'", 1, message)
| where hourofday(timestamp) in (6, 18)
| project timestamp, bypassYouTube, message
| order by timestamp desc
```

---

## 4. Key rotation — `BuildIndexerKeyRing`, `Rotate indexer api-key`

Indexer YouTube calls use a **key ring** persisted in Cosmos (`YouTubeIndexerKeyState`). Rotation happens on quota exhaustion.

### A. Key ring build + rotation in a time window

```kusto
AppTraces
| where TimeGenerated between (datetime(2026-06-19T17:50:00Z) .. datetime(2026-06-19T18:30:00Z))
| where AppRoleName == "indexer-infra"
| where Message has "BuildIndexerKeyRing"
    or Message has "Rotate indexer api-key"
    or Message has "Obtained api-key"
    or Message has "Persisted YouTube indexer key state"
    or Message has "Resuming YouTube indexer key ring"
    or Message has "quota exhausted"
    or Message has "Exceeded Quota"
| project TimeGenerated, Message
| order by TimeGenerated asc
```

### B. Scoped to indexer pass `operation_Id`

```kusto
let op = "5289449922f7727fbc0d998274a780a9";
AppTraces
| where OperationId == op
| where Message has "BuildIndexerKeyRing"
    or Message has "Rotate indexer"
    or Message has "SkipYouTubeUrlResolving"
    or Message has "quota"
| project TimeGenerated, Message
| order by TimeGenerated asc
```

### C. YouTube flags during 18:00 window

```kusto
AppTraces
| where TimeGenerated between (datetime(2026-06-19T17:58:00Z) .. datetime(2026-06-19T18:15:00Z))
| where AppRoleName == "indexer-infra"
| where Message has "BuildIndexerKeyRing"
    or Message has "Rotate indexer api-key"
    or Message has "TolerantYouTube"
    or Message has "skip-youtube"
    or Message has "bypass-youtube"
    or Message has "youTubeRefreshed"
    or Message has "SkipYouTubeUrlResolving"
    or Message has "quota exhausted"
| project TimeGenerated, Message
| order by TimeGenerated asc
```

**Red flag:** `Rotate indexer api-key` repeated until ring exhausted, then `SkipYouTubeUrlResolving` / `youtube-error='True'` on batch rollup.

---

## 5. Timer reliability — `RunHourly`, `HourlyCatchUp`, cold starts

| Function | Schedule | Role |
|----------|----------|------|
| `Hourly` (`RunHourly`) | `0 3 * * * *` (minute 3 each hour) | Start `HourlyOrchestration` if the hour has no run yet |
| `HourlyCatchUp` (`RunHourlyCatchUp`) | `0 8 * * * *` (minute 8 each hour) | Schedule missed hour if no instance for current hour |
| `HalfHourly` | `30 */1 * * *` | Separate half-hourly orchestration |

### A. RunHourly timeline (today)

```kusto
traces
| where timestamp > datetime(2026-06-19T00:00:00Z)
| where cloud_RoleName == "indexer-infra"
| where message has "RunHourly"
| project timestamp, message
| order by timestamp asc
```

### B. Skipped / catch-up / schedule failures

```kusto
AppTraces
| where TimeGenerated > ago(48h)
| where AppRoleName == "indexer-infra"
| where Message has "RunHourly skipped"
    or Message has "RunHourlyCatchUp scheduling missed"
    or Message has "RunHourlyCatchUp skipped"
    or Message has "Failure to execute" and Message has "HourlyOrchestration"
| project TimeGenerated, Message
| order by TimeGenerated desc
```

### C. Cold start / host lock (18:00 miss pattern)

Long gap between `RunHourly initiated` and `HourlyOrchestration.RunAsync initiated` often indicates **cold start** or **host lock lease** delay:

```kusto
AppTraces
| where TimeGenerated between (datetime(2026-06-19T17:58:00Z) .. datetime(2026-06-19T18:05:00Z))
| where AppRoleName == "indexer-infra"
| where Message has "Host started"
    or Message has "Initializing"
    or Message has "Loading functions metadata"
    or Message has "Host lock lease acquired"
    or Message has "RunHourly"
    or Message has "HourlyOrchestration"
| project TimeGenerated, Message
| order by TimeGenerated asc
```

### D. Full 18:00 timeline (host + orchestration + batch 4)

```kusto
AppTraces
| where TimeGenerated between (datetime(2026-06-19T17:50:00Z) .. datetime(2026-06-19T18:30:00Z))
| where AppRoleName == "indexer-infra"
| where Message has "RunHourly"
    or Message has "HourlyOrchestration"
    or Message has "Selected indexer passes"
    or Message has "Host started"
    or Message has "Host lock lease"
    or Message has "BuildIndexerKeyRing"
    or Message has "Rotate indexer"
    or Message has "Indexer pass"
    or Message has "Batch 4:"
    or Message has "8a0c0f4e"
    or Message has "Jakub Jahl"
    or Message has "SkipYouTube"
    or Message has "quota"
    or Message has "bypass-youtube"
    or Message has "batch-4-rollup"
| project TimeGenerated, Message
| order by TimeGenerated asc
```

---

## 6. Quota report — Cosmos + flush logs at 06:55 UTC

`YouTubeQuotaReport` timer runs **06:55 UTC daily** (`0 55 6 * * *`). Flushes prior Pacific quota day to Cosmos **`LookUps`** container (`type = 'YouTubeQuotaReport'`).

### A. Flush confirmation in logs

```kusto
AppTraces
| where TimeGenerated > ago(7d)
| where AppRoleName == "indexer-infra"
| where Message has "Flushing YouTube quota usage report"
    or Message has "Saved YouTube quota report"
| project TimeGenerated, Message
| order by TimeGenerated desc
```

The `Saved YouTube quota report` line includes report-level counters: `podcastsNotIndexedDueToQuota`, `podcastsNotEnrichedDueToQuota`, `ringExhaustionCount`, `nonQuotaErrorCount` (see section 6D for Cosmos field definitions).

### B. Quota / bypass signals near YouTube hours

```kusto
traces
| where timestamp > ago(72h)
| where cloud_RoleName == "indexer-infra"
| where message has "SkipYouTubeUrlResolving"
    or message has "YouTubeQuota"
    or message has "quota exhausted"
    or message has "Exceeded Quota"
| project timestamp, message
| order by timestamp desc
| take 50
```

### C. 06:00 UTC pass quota context

```kusto
traces
| where timestamp between (datetime(2026-06-19T06:00:00Z) .. datetime(2026-06-19T06:30:00Z))
| where cloud_RoleName == "indexer-infra"
| where message has "SkipYouTubeUrlResolving"
    or message has "quota"
    or message has "YouTubeQuota"
    or message has "bypass-youtube: 'False'"
| project timestamp, message
| order by timestamp asc
```

### D. Cosmos — daily quota report document

**Cosmos targets:** account `cultpodcasts-db`, RG `AutomatedData`, database `cultpodcasts-db`, container **`LookUps`**, document `type = 'YouTubeQuotaReport'`.

Azure CLI has **no** `az cosmosdb sql query` (control plane only). Use **Cosmos DB Shell** or [`scripts/query-cosmos-lookups.ps1`](../scripts/query-cosmos-lookups.ps1).

**Cosmos DB Shell** (after `dotnet tool install --global CosmosDBShell --prerelease` and `az login`):

```powershell
$yesterday = (Get-Date).ToUniversalTime().AddDays(-1).ToString("yyyy-MM-dd")

cosmosdbshell --connect https://cultpodcasts-db.documents.azure.com:443/ `
  --connect-subscription a6b8f1a2-6163-41bc-aa6d-e33928939a6e `
  --connect-resource-group AutomatedData `
  -c "cd cultpodcasts-db/LookUps; query `"SELECT TOP 1 c.id, c.reportDate, c.sourceApplication, c.podcastsNotIndexedDueToQuota, c.podcastsNotEnrichedDueToQuota, c.ringExhaustionCount, c.nonQuotaErrorCount, c.keys FROM c WHERE c.type = 'YouTubeQuotaReport' AND c.reportDate = '$yesterday' AND c.sourceApplication = 'Indexer' ORDER BY c._ts DESC`""
```

**Script:**

```powershell
.\scripts\query-cosmos-lookups.ps1 -Query QuotaReport -ReportDate $yesterday
```

**Report-level counters** (Pacific quota day rollup):

| Field | Meaning |
|-------|---------|
| `podcastsNotIndexedDueToQuota` | Podcasts skipped for indexing when the key ring was exhausted |
| `podcastsNotEnrichedDueToQuota` | Podcasts indexed but YouTube enrichment skipped due to quota |
| `ringExhaustionCount` | Times the indexer key ring was fully exhausted |
| `nonQuotaErrorCount` | YouTube API failures not attributed to quota (auth, 5xx, etc.) |

**Per-key stats** (`keys[]`, `usedIndexerKeys[]`, `unusedIndexerKeys[]`):

| Field | Meaning |
|-------|---------|
| `quotaHits` | API responses indicating quota exhaustion |
| `quotaUsed` | Quota units charged by Google (when reported) |
| `estimatedQuotaUsed` | Estimated units consumed from operation counts × per-call costs |
| `quotaConsumedByOperation` | Breakdown: `searchList`, `channelsList`, `playlistItemsList`, `playlistsList`, `videosList` |
| `dailyLimit` | Configured daily limit for the key (typically 10,000) |
| `capacityHint` | `quota-exhausted` vs `spare-capacity-candidate` |

Compare `estimatedQuotaUsed` to `dailyLimit` for headroom. High `ringExhaustionCount` or `podcastsNotIndexedDueToQuota` on a report day correlates with batch 3–4 `skip-youtube='True'` / `youtube-error='True'` rollups (sections 4, 8).

### E. Cosmos — indexer key ring state

**Cosmos DB Shell:**

```powershell
cosmosdbshell --connect https://cultpodcasts-db.documents.azure.com:443/ `
  --connect-subscription a6b8f1a2-6163-41bc-aa6d-e33928939a6e `
  --connect-resource-group AutomatedData `
  -c "cd cultpodcasts-db/LookUps; query `"SELECT TOP 1 * FROM c WHERE c.type = 'YouTubeIndexerKeyState' ORDER BY c._ts DESC`""
```

**Script:**

```powershell
.\scripts\query-cosmos-lookups.ps1 -Query IndexerKeyState
```

---

## 7. Tomorrow morning checklist — 06:00 UTC validation (Jun 20, 2026)

Run after **~06:10 UTC** (allow orchestration + batch 4 to finish). Replace date literals with the validation day if needed.

### Step 1 — Timer fired

```kusto
AppTraces
| where TimeGenerated between (datetime(2026-06-20T05:58:00Z) .. datetime(2026-06-20T06:10:00Z))
| where AppRoleName == "indexer-infra"
| where Message has "RunHourly initiated" or Message has "hourly-scheduled"
| project TimeGenerated, Message
| order by TimeGenerated asc
```

- [ ] `RunHourly initiated hour-utc='6'`
- [ ] `hourly-scheduled trigger='RunHourly' hour-utc='6'`
- [ ] No `RunHourly skipped` (unless this hour already had a run — see its `Reason`)

### Step 2 — Passes 3–4 + YouTube enabled

```kusto
AppTraces
| where TimeGenerated between (datetime(2026-06-20T05:58:00Z) .. datetime(2026-06-20T06:45:00Z))
| where AppRoleName == "indexer-infra"
| where Message has "pass-selection" or Message has "batch-4-rollup"
| project TimeGenerated, Message
| order by TimeGenerated asc
```

- [ ] Under current cadence, upper-batch YouTube is at **03 / 09 / 15 / 21 UTC** (`first-pass='3'`, `last-pass='4'`, `youtube-enabled-hour='True'`). The Jun 20 06:00 window below is historical (pre every-3h change).
- [ ] `batch-4-rollup` with `skip-youtube='False'`, `success='True'`, `youtube-error='False'`
- [ ] Note `operation-id` from `batch-4-rollup` for deep-dive if failed

### Step 3 — Jakub indexed

```kusto
AppTraces
| where TimeGenerated between (datetime(2026-06-20T05:58:00Z) .. datetime(2026-06-20T06:45:00Z))
| where AppRoleName == "indexer-infra"
| where Message has "8a0c0f4e" or Message has "Jakub Jahl"
| project TimeGenerated, OperationId, Message
| order by TimeGenerated asc
```

- [ ] `Podcast: 'Jakub Jahl` / `IndexPodcastResult` with added or enriched episodes
- [ ] `YouTubeDiscoveryPath` for podcast-id (Info or Warning)

### Step 4 — Cosmos ground truth

Use Cosmos DB Shell or the repo script (not `az cosmosdb sql query` — see section 6D).

```powershell
.\scripts\query-cosmos-lookups.ps1 -Query Podcast
.\scripts\query-cosmos-lookups.ps1 -Query Episodes
```

Or **Cosmos DB Shell** interactively:

```
CS> cd cultpodcasts-db/Podcasts
CS cultpodcasts-db/Podcasts> query "SELECT c.id, c.name, c.lastIndexed, c.latestReleased FROM c WHERE c.id = '8a0c0f4e-79e0-4d87-bcd5-2156fc0d2f9e'"

CS> cd cultpodcasts-db/Episodes
CS cultpodcasts-db/Episodes> query "SELECT c.id, c.title, c.release, c.urls FROM c WHERE c.podcastId = '8a0c0f4e-79e0-4d87-bcd5-2156fc0d2f9e' AND (CONTAINS(c.urls.youTube, 'hh4MIFHUzRM') OR CONTAINS(c.urls.youTube, 'wuSWvcS2Yfo')) ORDER BY c.release DESC"
```

- [ ] `lastIndexed` within ~15 min of 06:00 UTC run
- [ ] Target episodes have `urls.youTube` populated

### Step 5 — If failed, branch quickly

| Symptom | Next query / action |
|---------|---------------------|
| No `RunHourly` at 06:00 | Section 5C cold start; check Function App health / deployment |
| `RunHourly skipped` | This hour already has a run; `Reason` says which state it is in |
| `skip-youtube='True'` at 06:00 | Section 4 key rotation / quota exhaustion |
| Batch 4 ran, no Jakub logs | Section 3A batch membership |
| Jakub logs, no YouTube URLs | Section 2 on pass-4 `operation_Id`; verify Fix 2 deployed |
| `youtube-error='True'` on rollup | Section 4 + 6 quota report |

### Step 6 — 06:55 quota flush (same morning)

After 06:55 UTC, confirm prior day report saved (Section 6A) before concluding quota exhaustion.

---

## 8. Key ring exhaustion — day-by-day comparison

Indexer YouTube uses a **Cosmos-persisted key ring** (`YouTubeIndexerKeyState`) that **resumes within the same Pacific quota day**. Exhaustion mid-day leaves later YouTube hours with fewer keys. `Rotate indexer api-key` is **Information-level** and usually absent in production; use **`AppExceptions`** with `ring exhausted` and **`YouTubeAuthorityIndexingAudit`** instead.

**YouTube windows:** hours **0 / 3 / 6 / 9 / 12 / 15 / 18 / 21 UTC** (`hour % 3 == 0`). Passes **1–2** at even YouTube hours (0/6/12/18); passes **3–4** at odd YouTube hours (3/9/15/21). Expensive YouTube queries remain **once per day** on that cadence, rotating which batch is allowed (`(whole days since 31 Dec 2025) % 4`, continuous across year ends: pass 1 or 2 at hour 0, pass 3 or 4 at hour 3) — see `HourlyIndexingSchedule` / #1559.

### A. Ring exhaustion heatmap (14d)

```kusto
AppExceptions
| where TimeGenerated > ago(14d)
| where AppRoleName == "indexer-infra"
| where OuterMessage has "ring exhausted"
| extend day = startofday(TimeGenerated)
| extend hourUtc = hourofday(TimeGenerated)
| summarize exceptions = count() by day, hourUtc
| order by day desc, hourUtc asc
```

**Observed Jun 2026:** exhaustion only at **Jun 20 18:00** (135) and **Jun 24 12:00** (147) + **18:00** (136). All other days/hours in 14d: **zero** `ring exhausted` exceptions.

### B. YouTube-window pass outcomes (Warning rollups)

```kusto
AppTraces
| where TimeGenerated > ago(14d)
| where AppRoleName == "indexer-infra"
| where Message has "HourlyOrchestration indexer-pass-complete"
| extend hourUtc = toint(extract(@"hour-utc='(\d+)'", 1, Message))
| extend pass = toint(extract(@"pass='(\d+)'", 1, Message))
| extend skipYouTube = extract(@"skip-youtube='(True|False)'", 1, Message)
| extend youtubeError = extract(@"youtube-error='(True|False)'", 1, Message)
| extend podcastCount = extract(@"podcast-count='(\d+)'", 1, Message)
| where hourUtc in (0, 6, 12, 18)
| extend day = startofday(TimeGenerated)
| project day, hourUtc, pass, skipYouTube, youtubeError, podcastCount, TimeGenerated
| order by day desc, hourUtc asc, pass asc
```

### C. Authority bypass vs ring exhaustion (same window)

```kusto
AppTraces
| where TimeGenerated > ago(14d)
| where AppRoleName == "indexer-infra"
| where Message has "YouTubeAuthorityIndexingAudit"
| extend hourUtc = hourofday(TimeGenerated)
| extend day = startofday(TimeGenerated)
| extend inBatch = toint(extract(@"in-batch='(\d+)'", 1, Message))
| extend bypassed = toint(extract(@"youtube-bypassed='(\d+)'", 1, Message))
| where hourUtc in (0, 6, 12, 18)
| summarize totalInBatch = sum(inBatch), totalBypassed = sum(bypassed) by day, hourUtc
| order by day desc, hourUtc asc
```

**Healthy:** `totalBypassed` ≪ `totalInBatch` (e.g. Jun 25 06:00 — 3/86). **Exhausted:** `totalBypassed == totalInBatch` (e.g. Jun 24 12:00 — 95/95; Jun 24 18:00 — 86/86).

### D. Single evening window deep-dive (example: Jun 24 18:00 UTC)

```kusto
AppTraces
| where TimeGenerated between (datetime(2026-06-24T17:55:00Z) .. datetime(2026-06-24T18:30:00Z))
| where AppRoleName == "indexer-infra"
| where Message has "pass-selection"
    or Message has "indexer-operation-ids"
    or Message has "indexer-pass-complete"
    or Message has "batch-4-rollup"
    or Message has "YouTubeAuthorityIndexingAudit"
| project TimeGenerated, OperationId, Message
| order by TimeGenerated asc
```

Jun 24 18:00 operation IDs: orchestration `8febe8aa2e19fdc545db0367df7eb3e6`; pass 3 `73d5717d-9ef1-5449-a7f6-6d2b218128e7`; pass 4 `4ed40d0f-ded2-5535-ac06-382ffa643ae6`.

### E. Compare exhaustion day vs non-exhaustion day (exceptions)

```kusto
let exhaustedDay = datetime(2026-06-24);
let healthyDay = datetime(2026-06-17);
AppExceptions
| where AppRoleName == "indexer-infra"
| where startofday(TimeGenerated) in (exhaustedDay, healthyDay)
| where hourofday(TimeGenerated) in (6, 18)
| extend day = startofday(TimeGenerated)
| extend hourUtc = hourofday(TimeGenerated)
| summarize
    ringExhausted = countif(OuterMessage has "ring exhausted"),
    quotaForbidden = countif(OuterMessage has "Exceeded Quota" or OuterMessage has "exceeded your")
  by day, hourUtc
| order by day desc, hourUtc asc
```

### F. Pre-window depletion check (same Pacific day)

Before blaming 18:00 alone, check whether **12:00** already exhausted the ring:

```kusto
AppExceptions
| where AppRoleName == "indexer-infra"
| where OuterMessage has "ring exhausted"
| where startofday(TimeGenerated) == datetime(2026-06-24)
| summarize count() by hourofday(TimeGenerated)
| order by hourofday_TimeGenerated asc
```

Jun 24: **147 @ 12:00**, then **136 @ 18:00** — evening inherited a dead ring from the noon window.

### G. az CLI one-liner (ring exhaustion heatmap)

```powershell
az monitor log-analytics query -w 2b1c62ee-689f-422a-816b-be1605ae88fa -t P14D --analytics-query "AppExceptions | where AppRoleName == 'indexer-infra' | where OuterMessage has 'ring exhausted' | extend day = startofday(TimeGenerated), hourUtc = hourofday(TimeGenerated) | summarize count() by day, hourUtc | order by day desc" -o json
```

**Note:** use **single-line** `--analytics-query` with `-t P14D`; multi-line heredocs can return unfiltered workspace noise.

---

## 9. Spotify enrichment misses — market, non-playable, pagination cap

When an episode never merges its Spotify URL, these three signals separate "Spotify never returned the row" from "the matcher rejected it".

### A. All Spotify enrichment failure signals (24h)

```kusto
AppTraces
| where TimeGenerated > ago(24h)
| where AppRoleName == "indexer-infra"
| where Message startswith "Spotify enrich miss:"
   or Message startswith "Spotify episode not available in market:"
   or Message startswith "Spotify pagination circuit-breaker tripped:"
   or Message startswith "Skipping Spotify episode"
| project TimeGenerated, SeverityLevel, Message, OperationId
| order by TimeGenerated desc
```

`SeverityLevel == 3` (Error) is a dropped market-unavailable episode or a tripped circuit breaker; `2` (Warning) is an enrich miss, another non-playable skip, or `Spotify episode returned despite market:` (kept on a direct episode-id lookup, show listing or catalogue match; one per age-restricted episode per listing run — that prefix is intentionally absent from the skip filter above).

### B. Ascending pagination circuit breaker (quota cap hit)

For oldest-first (`spotifyEpisodesQueryIsExpensive`) catalogues, indexing now uses Spotify's `Total` and `Limit` metadata to jump directly to the final page and walks backwards toward `ReleasedSince`. That backwards walk is bounded by the small `AscendingEpisodePaginator.MaxWalkBackPages`; the larger `SimpleEpisodePaginator.MaxPages` bounds only the forward crawl from offset zero, used when Spotify omits paging metadata. Both trips share the message prefix below — `walk-back='true'` identifies the backwards walk, `reverse-chronological='false'` the forward crawl.

```kusto
AppTraces
| where TimeGenerated > ago(7d)
| where Message startswith "Spotify pagination circuit-breaker tripped:"
| project TimeGenerated, AppRoleName, Message
| order by TimeGenerated desc
```

Repeated trips for the same show mean the requested release window spans more pages than the safety limit, or Spotify omitted the metadata needed for the end jump. Investigate rather than ignoring the Error.

### C. Market-unavailable episodes by show

```kusto
AppTraces
| where TimeGenerated > ago(30d)
| where Message startswith "Spotify episode not available in market:"
| parse Message with * "episode-id='" episodeId "'" * "market='" market "'" *
| summarize occurrences = count(), latest = max(TimeGenerated) by episodeId, market
| order by latest desc
```

---

## 10. YouTube playlist pagination — Arbitrary circuit breaker

Curated playlists (`youTubePlaylistOrder = Arbitrary`) walk at 50 items/page capped by `ArbitraryYouTubePlaylistWalk.MaxPages` (20 ≈ 1000 items). A trip means the playlist is larger than the safety budget — reclassify or shrink it rather than raising the cap casually. Design: [catalogue-pagination.md](catalogue-pagination.md), [youtube-playlist-order.md](youtube-playlist-order.md).

### A. Arbitrary walk circuit-breaker trips (7d)

```kusto
AppTraces
| where TimeGenerated > ago(7d)
| where Message startswith "YouTube arbitrary-playlist walk circuit-breaker tripped:"
| project TimeGenerated, AppRoleName, Message, OperationId
| order by TimeGenerated desc
```

### B. YouTube playlist signals together (flag flips + playlist id change + Arbitrary cap + discovery path)

```kusto
AppTraces
| where TimeGenerated > ago(24h)
| where AppRoleName == "indexer-infra" or AppRoleName == "api-infra"
| where Message startswith "YouTube arbitrary-playlist walk circuit-breaker tripped:"
   or Message startswith "YouTube expensive-query flag flipped:"
   or Message startswith "YouTube playlist id changed:"
   or Message has "YouTubeDiscoveryPath"
| project TimeGenerated, AppRoleName, SeverityLevel, Message, OperationId
| order by TimeGenerated desc
```

### C. Playlist id swaps only (7d)

```kusto
AppTraces
| where TimeGenerated > ago(7d)
| where Message startswith "YouTube playlist id changed:"
| project TimeGenerated, AppRoleName, Message, OperationId
| order by TimeGenerated desc
```

---

## 11. Episode lookup planner — per-lookup outcome and request guard

`CatalogueLookupExecutor` logs one Information line per Spotify/Apple single-episode lookup (`Catalogue episode lookup:`). `CatalogueRequestGuard` logs `Catalogue request timeout guard fired:` at Warning. The Information line reaches App Insights only because function apps raise `RedditPodcastPoster.EpisodeLookup` to Information: in `Cloud/Azure/ApplicationLogLevels.cs` (the worker filter) and in each app's `host.json`. `FunctionHost.Tests` `EpisodeLookupLogLevelRules` pins this. `stage` is the strategy that matched, `miss`, `skipped-no-show` (Index lookup for a podcast with no show id on that platform: `plan='none'`, `pages-read=0`, no API call), or `skipped-unchanged` (Index miss memory on the `EpisodeLookupMisses` Cosmos document keyed by podcast id: catalogue fingerprint unchanged within the retry window, #1558). Design: [catalogue-pagination.md](catalogue-pagination.md), [EpisodeLookup README](../Class-Libraries/RedditPodcastPoster.EpisodeLookup/README.md).

### A. Outcomes by platform / flow / stage (7d)

```kusto
AppTraces
| where TimeGenerated > ago(7d)
| where Message startswith "Catalogue episode lookup:"
| extend Platform = extract(@"platform='([^']*)'", 1, Message),
         Flow = extract(@"flow='([^']*)'", 1, Message),
         Stage = extract(@"stage='([^']*)'", 1, Message),
         PagesRead = toint(extract(@"pages-read=(\d+)", 1, Message))
| summarize Lookups = count(), AvgPages = avg(PagesRead), MaxPages = max(PagesRead) by AppRoleName, Platform, Flow, Stage
| order by Lookups desc
```

### A2. Classification cost per hour (24h, #1557)

`candidates`, `classified` and `classify-ms` are appended after `pages-read`. Compare `classify-ms` with the slow `enrich` seconds from the `IndexerPodcastStage` query below (same hour buckets).

`classify-ms` also covers the ignore-list lookup for lookups with `classified=0` (not enriching a YouTube-discovered episode), so only rows with `classified > 0` measure subject/guest classification. The query filters to them. `classified` counts candidates handed to classification, which may be served from the classifier's per-scope memo.

```kusto
AppTraces
| where TimeGenerated > ago(24h)
| where Message startswith "Catalogue episode lookup:"
| extend Platform = extract(@"platform='([^']*)'", 1, Message),
         Flow = extract(@"flow='([^']*)'", 1, Message),
         Candidates = toint(extract(@"candidates=(\d+)", 1, Message)),
         Classified = toint(extract(@"classified=(\d+)", 1, Message)),
         ClassifyMs = tolong(extract(@"classify-ms=(\d+)", 1, Message))
| where isnotnull(ClassifyMs) and Classified > 0
| summarize Lookups = count(), Candidates = sum(Candidates), Classified = sum(Classified), ClassifySec = round(sum(ClassifyMs) / 1000.0, 0) by hr = hourofday(TimeGenerated), Platform, Flow
| order by hr asc
```

Slow `enrich` seconds per hour to compare against:

```kusto
AppTraces
| where TimeGenerated > ago(24h)
| where Message startswith 'IndexerPodcastStage' and Message has "slow-previous-stage='True'"
| parse Message with * "previous-stage='" prev "' previous-stage-ms='" ms:long "'" *
| summarize podcasts=count(), sec=round(sum(ms)/1000.0,0) by hr=hourofday(TimeGenerated), prev
| order by hr asc
```
### B. One podcast or episode (24h)

```kusto
AppTraces
| where TimeGenerated > ago(24h)
| where Message startswith "Catalogue episode lookup:"
| where Message has "<podcast name or episode title fragment>"
| project TimeGenerated, AppRoleName, Message, OperationId
| order by TimeGenerated desc
```

### C. Request guard timeouts (7d)

```kusto
AppTraces
| where TimeGenerated > ago(7d)
| where Message startswith "Catalogue request timeout guard fired:"
| project TimeGenerated, AppRoleName, Message, OperationId
| order by TimeGenerated desc
```

---

## Parallel-passes soak (#1560)

App setting `indexer__ParallelPasses`: `Off` (default / absent), `OddHours`, `All`. Jon flips the setting; agents do not. YouTube-enabled hours (`hourUtc % 3 == 0`) stay sequential with `reason='youtube-hour'` so absolute YouTube quota flush cannot race across instances.

| Stage | Setting | Length | Coverage |
| --- | --- | --- | --- |
| A | `OddHours` | 3 days | **24** parallel odd non-YouTube runs (8/day × 3); 4 odd YouTube hours/day stay sequential; 12 even sequential controls/day × 3 |
| B | `All` | 7 days | Non-YouTube hours parallel (incl. even); YouTube hours sequential |

### Parallel decision log

```kusto
AppTraces
| where TimeGenerated > ago(2d)
| where AppRoleName == "indexer-infra"
| where Message startswith "HourlyOrchestration parallel-passes="
| project TimeGenerated, Message, OperationId
| order by TimeGenerated desc
```

### Soak error rollup (replace `<stage start>`)

```kusto
let start = datetime(<stage start>);
let par = AppTraces
| where TimeGenerated > start and Message startswith 'HourlyOrchestration parallel-passes='
| parse Message with * "parallel-passes='" parallel "'" * "hour-utc='" hr:int "'" *
| project slot = bin(TimeGenerated, 1h), parallel;
AppTraces
| where TimeGenerated > start
| extend kind = case(
    Message has 'Too-Many-Requests Failure with Spotify-API', 'spotify-429',
    Message startswith 'IndexerPassComplete' and Message has "spotify-error='True'", 'pass-spotify-error',
    Message startswith 'Failure calling apple-api', 'apple-http-failure',
    Message startswith 'IndexerPodcastBudgetExceeded', 'budget-exceeded',
    Message startswith 'HourlyOrchestration indexer-pass-failed', 'pass-failed', '')
| where kind != ''
| extend slot = bin(TimeGenerated, 1h)
| join kind=leftouter par on slot
| summarize n = count() by kind, parallel
```

Pass/fail criteria and stages: GitHub issue #1560. Also compare `orchestration:HourlyOrchestration` p50/p95 from `AppRequests` split by `parallel`.

---

## PowerShell helper — run a query file

```powershell
$workspaceId = "2b1c62ee-689f-422a-816b-be1605ae88fa"
$query = Get-Content -Raw ".tmp-q18-batch4.kql"   # or paste from this doc
az monitor log-analytics query -w $workspaceId --analytics-query $query -o json | Out-File .tmp-query-out.json
```

---

*Created Jun 2026 for indexing investigation handoff.*

### Podcasts repeatedly cut by the per-podcast budget

```kusto
traces
| where timestamp > ago(2d)
| where message startswith "IndexerPodcastBudgetExceeded"
| extend podcastId = extract(@"podcast-id='([^']+)'", 1, message),
         podcastName = extract(@"podcast-name='([^']*)'", 1, message),
         stage = extract(@"stage='([^']*)'", 1, message),
         expensivePass = extract(@"expensive-pass='([^']*)'", 1, message)
| summarize cuts = count(), lastCut = max(timestamp), stages = make_set(stage, 5),
            expensive = countif(expensivePass == "True") by podcastId, podcastName
| where cuts >= 2
| order by cuts desc
```

