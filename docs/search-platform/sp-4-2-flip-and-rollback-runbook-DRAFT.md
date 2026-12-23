# SP-4.2 production flip and rollback runbook (DRAFT)

> **DRAFT. NOT APPROVED. NOTHING HAS BEEN EXECUTED.**
> Planning text for Jon's review, rewritten 17 Dec 2026 from the D1 cutover-readiness findings
> (read-only groom, about 17:05 UTC) for [Api#231](https://github.com/cultpodcasts/Api/issues/231)
> (SP-4.2, Blocked by SP-4.1 / [Api#230](https://github.com/cultpodcasts/Api/issues/230)). It
> authorises no Worker deploy, no migration, no production engine switch, no Azure Search change,
> no flag change and no production write. Every production step is **Jon-only**: no agent performs
> or approves one. Anything not verified is marked **UNVERIFIED**; no mechanism has been invented.
> Open decisions are listed in section 10 and are not assumed.

Sources read: [README.md](./README.md), [agent-handoff.md](./agent-handoff.md),
[switchover-plan.md](./switchover-plan.md), [sync-and-replication.md](./sync-and-replication.md),
[known-bugs.md](./known-bugs.md), [../search-platform-epic.md](../search-platform-epic.md), RPP
#1316 / #1317 / #1863, Api#230 / #231 / #318 / #369 / #401 / #402 / #403, Api
`docs/workers-builds-deploy.md` and `docs/search-shadow-soak.md`, and read-only `gh` / `cf`
queries on 17 Dec 2026. The Api and RPP clones were not touched.

## Current state, 23 Dec 2026 (read this first; it supersedes older text below where they differ)

Production state in the first table was verified read-only by another agent session, **not** by the
author of this section, unless the row names a `gh` check. No production query, write, deploy, merge
or flag change was made to write this.

| Item | State | Source |
|------|-------|--------|
| D1 migrations 0005, 0006, 0007 | Applied 17:01Z 23 Dec | Other session |
| Production `search` Worker | Deployed 17:04:23Z, version `e7d19596` (commit `c6dd772`, includes the hedge) | Other session; `search-stack` run [51389083478](https://github.com/cultpodcasts/Api/actions/runs/51389083478) succeeded (`gh`) |
| D1 reads and admin writes after the deploy | OK; `entra.accepted` and `search_admin.ok` on the 17:04 pushes | Other session |
| [Api#441](https://github.com/cultpodcasts/Api/pull/441), [#318](https://github.com/cultpodcasts/Api/pull/318), [#440](https://github.com/cultpodcasts/Api/pull/440), [RPP#2016](https://github.com/cultpodcasts/RedditPodcastPoster/pull/2016) | Merged 23 Dec 16:33-16:56Z | `gh` |
| `searchPrimaryEngine` | `azure` in production and preview (option B); `searchShadowSampleRate` 0.3 | Api `main` `wrangler.jsonc` |
| Not re-checked | `d1_migrations` has 7 rows / `schema_version` 7 / row count unchanged; `search: request arrival` lines; one hourly run with no missing-column error | The phrase-first report prints `schema_version` |

### Remaining steps (numbers from the 23 Dec go-live list on #1312)

| Step | Who | What | State |
|------|-----|------|-------|
| 2-7 | | Option B refresh, hedge, #318 merge, migrations, Worker apply | Done (step 6 checks: see "Not re-checked") |
| 1 | Jon | (a) OK a writing `D1SearchReconcile` before the flip; (c) whether a preview soak is still wanted ((b), SLO 4 for empty-`orderby`, is decided: see below) | Open |
| 8 | Agent | Read arrival and `d1 read` lines and one hourly run (needs Jon's OK for the log read); #2000 is closed | Part done |
| 9 | Jon | Live phrase-first proof (below) | Open |
| 10 | Agent review, Jon merges | RPP#1712 (podcast ids, ids on): main merged in; needs a fresh review; keep its provision out of the flip window. Then [#2018](https://github.com/cultpodcasts/RedditPodcastPoster/issues/2018) (hydrate and reconcile) | Open; **#2018 gates the flip** |
| 11 | | #318 merged. `api-preview` was **not** switched to `d1`, and [Api#230](https://github.com/cultpodcasts/Api/issues/230) closed on the merge | Preview soak not run |
| 12 | Jon (access), Agent (read) | Re-soak: **first full day 24 Dec 2026 UTC** | Running |
| 13 | Agent | Export typed queries, run S1-S8 once, record Azure p95/p99 baselines | Needs Jon's OK for the log read |
| 14 | Jon | `D1SearchReconcile --full` dry run, then `--write` if agreed | Open (timer dry run Sunday 27 Dec 04:30Z) |
| 15 | Jon, or agent on a typed go | Typed replay (below) | Open |
| 16 | Jon | Approve and merge this runbook | Open (draft) |
| 17-25 | Jon / agent | Window, typed GO, freeze, record live `api` version, flip and revert PRs, verify, website#704, close out | Not started. The flip and revert PRs can now be prepared |

### Re-soak rule and dates

**Decided, as written on the tickets:**

- Q8, [#1863](https://github.com/cultpodcasts/RedditPodcastPoster/issues/1863#issuecomment-7816692978):
  "re-soak is at least 3 green days on the new Worker and final config (after Api#408 is deployed and
  any hedge lands)".
- Q-B, [#1863](https://github.com/cultpodcasts/RedditPodcastPoster/issues/1863#issuecomment-7816616338):
  "D1 availability is judged over a **rolling 7-day window**, not a single day", with the shadow
  sample rate raised to 0.3.
- Q11/Q12, same comment as Q8: "availability limit is 0.1% unavailable over a rolling 7 days
  (investigate beyond it)". The hard rollback trigger there applies after the flip.

Day 1 is **24 Dec 2026 UTC**, so the earliest possible evaluation is after **27 Dec 00:00Z**.

**Decided by Jon, 23 Dec 2026** (relayed by another agent session; his words):

- "yes consecutive": the 3 green days must be **consecutive**.
- "breach's FIX restarts count": after a breach the count restarts from the **breach's fix**.
- "7 day availability already counts": the rolling 7-day availability figure counts **as it stands**,
  including pre-deploy samples while the window holds them. The "since 24 Dec" figure is information only.
- "browse requests with no sort order must be kept in. they will be the main source of search (other
  than driving series & playable pages)": empty-`orderby` browse samples **stay in SLO 4**. No
  exemption and no code change. (Website code sends `orderby` "" mainly with typed text, for best
  match; with no text it defaults to release descending.)
- "i watch rollback trigger": Jon watches the 5% / 15 minute rollback trigger (section 6).

What a green day means today, from the Api soak doc (not a separate Jon decision for the re-soak):
SLOs 1-4 met, with at least 200 samples, and at least 50 browse samples for SLO 4; a day under the
minimum has no verdict. SLO 5 is drift at most 0.5% from the reconcile.

- The dashboard still shows a 7-day target and a per-day availability cell; neither is this gate. Its
  streak also counts days before 24 Dec, which do not count.
- Any Api merge redeploys production `api` during the soak; any `workers/search` deploy changes the
  code under test.

### Daily soak read (read-only; needs Jon)

No agent runs this without Jon's typed go. It needs a token with **Account Analytics: Read** only.
Alternative with no token: Jon opens <https://api.cultpodcasts.com/docs/search-shadow-soak> (admin
sign-in). The SQL is cut down from `soakQueries` in Api `src/searchShadowSoak.ts`; the API call is the
Analytics Engine SQL API. Not run.

```powershell
& {
  $account = Read-Host 'Cloudflare account id'
  $token = Read-Host 'API token (Account Analytics: Read)' -MaskInput
  $sql = @"
SELECT toStartOfInterval(timestamp, INTERVAL '1' DAY) AS bucket_day,
 sum(_sample_interval) AS samples,
 sumIf(_sample_interval, double3 = 1) AS unavailable,
 sumIf(_sample_interval, double5 = 1) AS countSamples,
 sumIf(_sample_interval, double5 = 1 AND double6 = 1) AS countWithin,
 sumIf(_sample_interval, double9 = 1 AND double7 = 1) AS browseSamples,
 sumIf(_sample_interval, double9 = 1 AND double7 = 1 AND double8 = 1) AS browseOk,
 sumIf(_sample_interval, blob1 = 'text') AS textSamples,
 sumIf(_sample_interval, blob9 != '') AS hedged
FROM search_shadow
WHERE timestamp >= toDateTime('2026-12-18 00:00:00')
GROUP BY bucket_day ORDER BY bucket_day
FORMAT JSON
"@
  $latency = @"
SELECT toStartOfInterval(timestamp, INTERVAL '1' DAY) AS bucket_day,
 quantileExactWeighted(0.95)(double1, _sample_interval) AS azureP95,
 quantileExactWeighted(0.95)(double2, _sample_interval) AS d1P95
FROM search_shadow
WHERE double4 = 1 AND timestamp >= toDateTime('2026-12-18 00:00:00')
GROUP BY bucket_day ORDER BY bucket_day
FORMAT JSON
"@
  $uri = "https://api.cloudflare.com/client/v4/accounts/$account/analytics_engine/sql"
  $ask = { param($q) (Invoke-RestMethod -Method Post -Uri $uri -Headers @{ Authorization = "Bearer $token" } -Body $q).data }
  $days = @(& $ask $sql)
  $days | Format-Table -AutoSize
  & $ask $latency | Format-Table -AutoSize
  $rate = { param($rows) $n = 0.0; $u = 0.0; foreach ($r in $rows) { $n += [double]$r.samples; $u += [double]$r.unavailable }; if ($n) { '{0:P3} ({1} of {2})' -f ($u / $n), $u, $n } }
  foreach ($d in $days) {
    $day = [datetime]$d.bucket_day
    [pscustomobject]@{
      day      = $day.ToString('yyyy-MM-dd')
      rolling7 = & $rate ($days | Where-Object { [datetime]$_.bucket_day -le $day -and [datetime]$_.bucket_day -gt $day.AddDays(-7) })
      since24  = & $rate ($days | Where-Object { [datetime]$_.bucket_day -le $day -and [datetime]$_.bucket_day -ge [datetime]'2026-12-24' })
    }
  }
}
```

Per complete day (today's rows are partial): `samples` >= 200 and `browseSamples` >= 50, else no
verdict; `countWithin/countSamples` >= 0.99; `browseOk/browseSamples` >= 0.95; `d1P95` <= `azureP95`;
availability <= 0.1% (`rolling7` gates, as it stands; `since24` is information only).

### Live phrase-first proof (step 9, Jon runs it)

Checked against Api `main` `c6dd772`: `package.json` script `search:ranking:live`,
`workers/search/harness/live-proof.live.ts` and `harness/live/{proof,rest-transport,read-only-d1}.ts`.
The harness runs the search code **in the checkout** over production D1 through a read-only adapter.
The block therefore needs the Api clone free (no other session writing in it), switches it to
`main` and back, and refuses to run if the search Worker source differs from the deployed commit or
anything under `workers/search` is edited or untracked. `e7d19596` is only a label in the report:
nothing checks it is the live version. It needs a **D1 read** token. Not run.

```powershell
& {
  Set-Location C:\Users\jonbr\source\repos\Api
  $was = git branch --show-current
  try {
    git switch main; if ($LASTEXITCODE) { throw 'git switch failed' }
    git pull --ff-only; if ($LASTEXITCODE) { throw 'git pull failed' }
    git diff --quiet c6dd772 -- workers/search/src; if ($LASTEXITCODE) { throw 'workers/search/src differs from deployed c6dd772' }
    if (git status --porcelain -- workers/search) { throw 'workers/search has edited or untracked files' }
    Remove-Item workers\search\harness\out\live-proof.* -ErrorAction SilentlyContinue
    Remove-Item Env:SEARCH_LIVE_FILM_LIMIT, Env:SEARCH_REPLAY_INPUT, Env:SEARCH_REPLAY_LIMIT, Env:SEARCH_REPLAY_K -ErrorAction SilentlyContinue
    $env:SEARCH_RANKING_LIVE = '1'
    $env:CLOUDFLARE_ACCOUNT_ID = Read-Host 'Cloudflare account id'
    $env:SEARCH_LIVE_D1_ID = 'f3d9b5b2-7cfd-4194-8a85-e22d36aab42d'
    $env:SEARCH_LIVE_CONFIRM = $env:SEARCH_LIVE_D1_ID
    $env:SEARCH_LIVE_WORKER_VERSION = 'e7d19596'
    $env:CLOUDFLARE_API_TOKEN = Read-Host 'API token (D1 read)' -MaskInput
    npm run search:ranking:live
  } finally {
    Remove-Item Env:CLOUDFLARE_API_TOKEN -ErrorAction SilentlyContinue
    if ($was) { git switch $was }
  }
}
```

**Proof** (all of these, in `workers/search/harness/out/live-proof.md`; a zero exit alone is not
evidence, because a missing variable skips the test and still exits 0):

- the file exists and its `Generated:` time is this run;
- `Search schema_version: 7`;
- `Verdict: no failing case (N to review)`;
- `Film cases: X of X films run` with X above 0;
- each `review` row looked at by a person.

Post the result on #1317 and Api#225. It proves the engine code over production data, not the
deployed Worker's bytes, so the post-flip smoke (V3) still applies.

### Typed replay input (steps 13 and 15)

- **Smoke input (committed):** [`sp-4-2-replay-smoke-input.jsonl`](./sp-4-2-replay-smoke-input.jsonl),
  70 catalogue queries from Api `workers/search/harness/cases.ts`. It has no Azure ids, so its verdict
  is `INCONCLUSIVE` and it is **never a pass**; it only shows the token and harness work.
- **Real input (not prepared):** it needs the production log export. In Workers Observability, Worker
  `api`, filter `message = "search shadow"` and `queryKind = "text"`, from 24 Dec; export as
  `export.json` into the private notes folder, then run the conversion below there. Tried on made-up
  events only; the real export shape is not verified. Input and report hold real typed text: never
  git or GitHub.

```powershell
Get-Content export.json -Raw | ConvertFrom-Json | ForEach-Object { $_ } | ForEach-Object {
  $e = $_.source ?? $_
  if ($e.message -eq 'search shadow' -and $e.queryKind -eq 'text' -and $e.azure.status -eq 200 -and -not $e.azure.error) {
    $o = [ordered]@{ query = $e.queryText }
    if ($e.filter) { $o.filter = $e.filter }
    $o.expectedTopIds = @($e.azure.topIds | Where-Object { $_ })
    $o | ConvertTo-Json -Compress -Depth 4
  }
} | Set-Content replay-input.jsonl
```

To run either file (same conditions as the proof block; set the first line to the `.jsonl` file):

```powershell
& {
  $replayFile = Read-Host 'Full path of the replay .jsonl'
  Set-Location C:\Users\jonbr\source\repos\Api
  $was = git branch --show-current
  try {
    if (-not (Test-Path $replayFile)) { throw 'replay file not found' }
    $replayFile = (Resolve-Path $replayFile).Path
    git switch main; if ($LASTEXITCODE) { throw 'git switch failed' }
    git pull --ff-only; if ($LASTEXITCODE) { throw 'git pull failed' }
    git diff --quiet c6dd772 -- workers/search/src; if ($LASTEXITCODE) { throw 'workers/search/src differs from deployed c6dd772' }
    if (git status --porcelain -- workers/search) { throw 'workers/search has edited or untracked files' }
    Remove-Item workers\search\harness\out\replay-report.* -ErrorAction SilentlyContinue
    Remove-Item Env:SEARCH_LIVE_FILM_LIMIT, Env:SEARCH_REPLAY_LIMIT, Env:SEARCH_REPLAY_K -ErrorAction SilentlyContinue
    $env:SEARCH_REPLAY_INPUT = $replayFile
    $env:SEARCH_RANKING_LIVE = '1'
    $env:CLOUDFLARE_ACCOUNT_ID = Read-Host 'Cloudflare account id'
    $env:SEARCH_LIVE_D1_ID = 'f3d9b5b2-7cfd-4194-8a85-e22d36aab42d'
    $env:SEARCH_LIVE_CONFIRM = $env:SEARCH_LIVE_D1_ID
    $env:SEARCH_LIVE_WORKER_VERSION = 'e7d19596'
    $env:CLOUDFLARE_API_TOKEN = Read-Host 'API token (D1 read)' -MaskInput
    npm run search:replay:live
  } finally {
    Remove-Item Env:CLOUDFLARE_API_TOKEN, Env:SEARCH_REPLAY_INPUT -ErrorAction SilentlyContinue
    if ($was) { git switch $was }
  }
}
```

A pass is `workers/search/harness/out/replay-report.md` existing, with a `Generated:` time from this
run and the verdict `no divergence`. A skipped test exits 0 and writes nothing.

## 0. How a production `api` change reaches production (read this first)

1. **Production `api` auto-deploys on every merge to Api `main`** (Workers Builds; Api
   `docs/workers-builds-deploy.md`, Api#372 / #374). `cf workers deployments list --worker api`
   shows five production versions on 17 Dec (c5bb361e 15:23, aba2a0af 15:24, 83a26a00 16:50,
   0d5408a3 16:52, **0d9a90cf 16:56Z, live at read time, 100%**), each about one minute after an
   Api merge. The older wording ("api is not deployed by merge", "manual `npm run deploy`") is
   stale.
   - The flip is therefore: **merge the Api PR that sets production `searchPrimaryEngine: d1`**
     (and `searchD1Index: production`). The deploy follows within minutes with no separate
     command, so **the merge is the deploy approval** and needs Jon's explicit in-conversation
     approval for that exact merge (Api#231).
   - Merging Api#318 or any other Api PR also changes production `api` code.
   - **A version rollback is overwritten by the next Api `main` merge** (Workers Builds redeploys
     `main`). After redeploying an old version, also revert `main` or freeze Api merges until the
     incident is closed. This effect is strongly implied, not tested (UNVERIFIED).
   - Whether every Api file change triggers a production deploy, or only `api` paths, depends on
     dashboard build-watch settings and is UNVERIFIED (docs-only Api#402 still produced a version).
2. **The "swap `apihost`" wording is stale (Jon's Q1 option 1, 17 Dec 2026).** The D1 flip is the
   production `api` Worker's **`searchPrimaryEngine`** setting changing `azure` -> `d1`, **not**
   `apihost`. The epic, switchover plan and Api#231 body still say "swap `env.apihost`": read that
   as `searchPrimaryEngine`. **Merging the flip PR deploys production `api` automatically**
   (Workers Builds, section 0 item 1); there is no separate deploy command. Api PR #318 (SP-4.1, merged 23 Dec 2026) implements wrangler vars
   parsed in `src/searchEngine.ts`:

| Var | Values | Production (today) | Preview (today) |
|-----|--------|--------------------|-------------------|
| `searchPrimaryEngine` | `azure` / `d1` | `azure` | `azure` (a deliberate change sets `d1`) |
| `searchD1Index` | `production` / `preview` | `production` | `production` |

   Per the PR: when primary is `d1`, Azure is **not called** and there is **no Azure fallback**;
   each D1 attempt has a 3000 ms in-code timeout (`SEARCH_PRIMARY_TIMEOUT_MS`), one retry on
   timeout / thrown binding call / 5xx, then 504 (timeout) or 502 `UpstreamSearchError` stamped
   `@search.engine: d1`. The shadow sampler is skipped when primary is D1. The `SEARCH` service
   binding to the production `search` Worker is required. Whether to reword the epic and Api#231:
   Q1.
3. **(17 Dec, superseded: see "Current state" above.)** **Production search D1 is still at migration 0004** (re-read 17 Dec: `d1_migrations` ids 1-4,
   `schema_version` 4) and the production `search` Worker is still **1c9c9f28 (3 Dec 10:52)**.
   Nothing from migrations 0005-0007, the #346 retry work, SP-3.3 read reliability or Api#393
   tracing is in production. The soak Jon accepted measured the 3 Dec Worker, hence the re-soak
   (section 4).

## 1. Preconditions checklist

Nothing below is ticked on Jon's behalf. "Status" is the evidence on 17 Dec 2026, except P4, P6, P7 and P9 (23 Dec).

| # | Precondition | Status | Evidence / what is unmet |
|---|--------------|--------|---------------------------|
| P1 | **G0 parity baseline** | Met (historical) | [parity-evidence.md](./parity-evidence.md): 0.01% residual miss; 13,070 real shapes, 0 in-corpus misses (8 Nov 2026) |
| P2 | **G1 production engine / G2 sync content** | Met on read-only evidence | Production D1 (read-only SELECTs, 17 Dec): Episode 79,507; NewsReport 10,064; TvShowEpisode 633; Film 72 (34 with `alternative_titles`); guests on 1,522 rows; descriptions over 200 characters on 64,409 episodes (full descriptions stored); columns include `imdb_id`, `tmdb_id`, `tvdb_id`, `series_*_id`, `alternative_titles`, `alternative_titles_norm`, `title_norm`, `youtube_alternates`. Total 90,276. G1/G2 ticket comment history not read (UNVERIFIED). Cosmos per-kind and film counts versus D1 are UNVERIFIED |
| P3 | **`d1SearchProductionEnabled`** | On | `d1Search__Enabled = True` on `api-infra` and `indexer-infra` (one key read, 17 Dec); `true` in `Infrastructure/functions.bicepparam`. History since November UNVERIFIED. Weekly `D1SearchReconcile` outcomes and current drift UNVERIFIED (the App Insights query returned nothing) |
| P4 | **G3 soak (#1316)** | **Closed** (17 Dec 16:56); re-soak running | The 16 Dec pass ran on the 3 Dec Worker. The re-soak on the new Worker has 24 Dec as its first full day |
| P5 | **Typed-search sample caveat** | Unmet as evidence; open decision | Typed shadow samples were 5, 5, 2, 1, 1; the soak proves browse/filter equivalence (about 93.7% of traffic is subject filters, 1.5% free text) and little about free text. Mitigation: replay of captured typed queries (Api#403, merged) and/or a raised sample rate (Q-B) |
| P6 | **G4 phrase-first ranking in the production engine (#1317 / Api#225)** | **UNMET as proof** | Required: unquoted exact title and exact `alternativeTitles` return that document **first**; quoted phrases still phrases. Command: "Live phrase-first proof" above. Not run |
| P7 | **SP-4.1 (Api#230 / PR #318)** refreshed and merged | Met | Api#318 merged 23 Dec 16:43Z with preview default `azure` (option B) |
| P8 | **SP-4.3 (Api#232)** stale-client `podcastName` | Closed | Resolution: no alias needed, the D1 field map tolerates it. Re-verify with one smoke request after the flip (V1) |
| P9 | **Production `search` Worker on schema 7** | Met (reported) | Migrations 0005-0007 applied 17:01Z and the Worker deployed 17:04Z on 23 Dec (another session); `schema_version` not re-read |
| P10 | **Provision latch clear** | Unset on 17 Dec (re-check before any RPP merge that triggers a provision) | `PROVISION_LATCH` absent from repo variables. Never `bypass_provision_latch`, never delete it, never `scripts/deploy-*.ps1` as a workaround without Jon's in-conversation break-glass. Not needed for the search flip (a Worker var is not Functions infra) |
| P11 | **Explicit approval in-conversation for the flip merge** | UNMET (by design) | Api#231. Agents never flip |
| P12 | **FilmSearchPusher / films in D1** | See section 8 | Films are in D1 (72) |

## 2. Roles and gates

Every production step is **Jon-only**. Agents prepare evidence, read dashboards and `gh` / `cf`
output, draft text and do local, unpushed refreshes. Agents must not merge any Api PR, approve a
`cloudflare-production` deployment, dispatch the production search-stack workflow, edit production
wrangler vars, run `D1SearchReconcile --write`, rotate tokens or change a flag.

Gate order (from [switchover-plan.md](./switchover-plan.md)): G3 closed (done) -> SP-4.1 merged ->
production Worker on schema 7 -> re-soak green -> P6 proof -> Jon's explicit go for the flip merge.

## 3. Production search-stack apply (migrations 0005-0007 and Worker deploy)

**Done on 23 Dec 2026. The text below is the 17 Dec plan, kept as history; do not repeat it.**

Workflow "Search stack (Terraform, then deploy)" in Api (`.github/workflows/search-stack.yml`;
guard `infra/terraform/scripts/check-infra-applied.sh`).

- **Waiting run 50107167143** (push to main, head `9f0f4cf7`, 16:55:56Z): job "production: apply ->
  migrations -> deploy" is `waiting` on environment `cloudflare-production`. **Jon is to REJECT
  it.** By reading the guard script, approving it would pass the approval and then be refused: the
  last Terraform-counting commit is `56fb6aa2` (13 Dec, workflow-only) and the last successful
  production apply is run 47068489757 (3 Dec). **UNVERIFIED** until a run is observed. Never
  approve a stale-SHA run. Earlier queued runs 49250769583 (now `completed/failure`) and
  49676792834 (`cancelled`) are no longer live.
- Every later Api merge that touches `workers/search/**` queues another waiting run; a waiting run
  holds concurrency group `search-stack-production` (`cancel-in-progress: false`) and blocks the
  manual run. Reject each one, as the last cleanup immediately before the manual dispatch.
- **Instead: Jon runs a manual `workflow_dispatch` of the workflow on `main`, without
  `allow_d1_create`** (that input permits creating a D1 database), then approves environment
  `cloudflare-production`. Chain: plan + guard, apply, `wrangler d1 migrations apply
  cultpodcasts-search --remote` (0005, 0006, 0007), `wrangler deploy` of the search Worker (schema
  7). A manual dispatch always counts as "Terraform changed", so it runs the full chain.
  **UNVERIFIED** until observed.
- Pre-checks (Jon): HCP Terraform operational (Api#369 shows operational on 17 Dec 12:50Z); Jon's
  token-rotation decision on Api#369 (options A/B/C) is open and is on the critical path of the
  manual apply (UNVERIFIED whether it must precede it). Agents never rotate or create credentials.
- **Optional, before the dispatch:** Jon merges Api#373 (MCP auth0 module). It edits
  `search-stack.yml` and the guard scripts, so it raises the last "Terraform" commit; merging it
  **before** the single manual run lets that run satisfy the guard for everything after, whereas
  merging it after the apply makes the guard block the next package-only Api push until another
  production apply succeeds. It needs a fresh visible verdict on its live head first. Not required
  for D1.
- **Agent, read-only verify afterwards:** `d1_migrations` has 7 rows and `schema_version = '7'`
  (`cf d1 query` SELECT); `cf workers deployments list --worker search` shows a version newer than
  1c9c9f28; `/health` ok. Behaviour of the Worker between the migration apply and the deploy is
  UNVERIFIED (only a `/health` 503 is documented).
- RPP #1712 (podcast ids) **must not merge** until 0007 is applied and the new Worker is live
  (Jon, 16 Dec). Its own sequence is in section 4 step 8; it does not gate the flip.

## 4. Ordered cutover sequence (RPP -> Api -> website)

As of 23 Dec, steps 2, 3, 6 and 9 are done and step 7 is part done (its proof and replay are not run); see "Current state" above.

"(Jon)" needs Jon's hands or explicit in-conversation approval; "(agent)" has no production effect.

**Phase A: decisions and hygiene (no production change)**

1. (Jon) Answer the open items in section 10.
2. (agent) Refresh held PRs locally without pushing; close duplicate Api#397 only on Jon's OK
   (superseded by merged Api#399); draft the hedge note.
3. (Jon) Reject waiting run 50107167143 (section 3), as the last cleanup immediately before step 6.

**Phase B: RPP side**

4. RPP has **no** code that must merge before the apply. D1 dual-write is already on in production.
   Do not touch #1834 (submitStaging flag) in the D1 window. Re-check `PROVISION_LATCH` before any
   RPP merge that triggers a provision.

**Phase C: Api merges, then the Worker apply**

5. (Jon, optional) Merge Api#373 (see section 3).
6. (Jon) Manual production search-stack dispatch and `cloudflare-production` approval (section 3).
7. (agent, read-only) Verify schema 7 and the new Worker, then **run the live phrase-first proof
   (Api#401) and the typed replay (Api#403)** against production D1 data; post results on #1317 and
   Api#225. If the harness needs the 0005-0007 columns it only works after step 6 (UNVERIFIED).
8. (agent, then Jon; parallel, independent of the flip) RPP #1706 / #1712: fresh visible verdict
   and `review-acceptable` label on the live head (the conflict-fix rule: new head needs verdict
   and label in the same step); **Jon merges #1712** (a full bicep provision; watch the latch);
   #1712 itself turns the ids on (`d1SearchSendPodcastIds = true`; Jon, 23 Dec). The backfill is
   [#2018](https://github.com/cultpodcasts/RedditPodcastPoster/issues/2018), step 11b.
9. (Jon) **Before the soak clock starts:** merge Api#318 (per Jon's option, see below) and any
   hedge PR (Q-C) to Api `main`, and any sample-rate change (Q-B, about 0.3, a one-line wrangler
   var edit, merge = production deploy). Each Api merge deploys production `api` and queues a
   waiting search-stack run to reject. They land first so the soak covers the **final production
   code**. Api#318 options: A (merge main, resolve, push as is: api-preview becomes D1-primary),
   B (same merge, preview default `searchPrimaryEngine=azure`, inert; the groom's recommendation),
   C (leave held: defers the same work, the PR keeps rotting). The merge of Api#318 to main deploys
   production `api` but is behaviour-neutral while the production var is azure. Jon decides A/B/C.

**Phase D: re-soak**

10. **Jon's decision (Q8 option 1): at least 3 green days on the NEW search Worker /
    FINAL config** (**consecutive**, and restarting from a breach's fix: see "Re-soak rule and dates"; i.e. after the sample-rate PR Api#408 is deployed and any hedge lands), with the
    clock **started after Api#318 is merged** (and the last of steps 6, 9 and any rate change are
    live) so the soak covers the final code. Shadow stays on at rate 0.3 (Q-B). The agent reads the soak dashboard / `search_shadow` daily and reports; a day over the
    line is judged on the Q-B basis. Keep other Api merges to a minimum during the window (each
    redeploys production `api`).
11. (agent) Immediately before the flip, **record the live production `api` version** as the
    rollback target: `cf workers versions list --worker api` (version id and `searchShadow*`
    vars) and `cf workers deployments list --worker api`. **The earlier target 83bd9822 (17 Dec
    10:34) is stale**: it pre-dates Api#399 and later merges. Live was 0d9a90cf at 16:56Z on 17
    Dec and moves with every Api merge, so **re-record if any Api merge lands between recording
    and flipping**. Also (Jon, credentials) a `D1SearchReconcile --full` dry run: drift at most
    0.5%; compare D1 against Cosmos per kind (Film 72 in D1).
11a. **Typed-search replay (Q13 option 1, decided): PRE-FLIP step, before the typed GO.** Closes the
    typed-search evidence gap with (a) the Api#403 replay of captured typed queries before the flip
    and (b) the raised sample rate during the re-soak (Q-B, Api#408). Details:
    - **Who runs it:** Jon, or an authenticated agent holding a **read-only D1 token**. Agents do
      **NOT** run it against production unless Jon gives a **typed go naming the run**. Without
      that go an agent only prepares the input and reads the report Jon produced.
    - **Invocation (from Api `workers/search/README.md`, read via `gh api`, not executed):**
      `CLOUDFLARE_ACCOUNT_ID`, `CLOUDFLARE_API_TOKEN` (read-only D1, from the environment, never
      committed or pasted), `SEARCH_LIVE_D1_ID` (production `cultpodcasts-search`),
      `SEARCH_LIVE_CONFIRM` (same value), `SEARCH_LIVE_WORKER_VERSION`
      (`cf workers deployments list --worker search`), `SEARCH_REPLAY_INPUT=<path to the JSONL>`,
      optional `SEARCH_REPLAY_K` (1..50, default 10) and `SEARCH_REPLAY_LIMIT` (quick first run),
      then `npm run search:replay:live` from the Api clone. Whether it works against schema 4 or
      needs 0005-0007 is UNVERIFIED (see P6); it runs read-only through the #401 adapter and
      aborts on any refused write.
    - **Input:** JSONL, one object per line `{"query", "filter"?, "expectedTopIds"?}` built from
      the api Worker's `search shadow` log lines with `queryKind = "text"` (`queryText`, `filter`,
      `azure.topIds`; skip lines where `azure.status` is not 200 or `azure.error` is set), via
      Workers Observability. **The set is thin:** the sampler captures only a fraction of typed
      searches (typed shadow samples so far were 5, 5, 2, 1, 1; about 1.5% of traffic is free
      text). The raised sample rate (0.3) grows it during the re-soak. **If the set is thin, say
      so in the report and on #1317**; a `no divergence` verdict speaks only for the captured
      queries. How many queries were captured is UNVERIFIED until it is built.
    - **Privacy:** the input and the report (`harness/out/replay-report.md` / `.json`) contain
      **REAL TYPED TEXT**. They stay **out of git and public threads**; store only in the private
      notes folder; never paste queries into PRs or issues (post only counts and the verdict).
    - **Pass:** verdict `no divergence` only; `INCONCLUSIVE`, `DIVERGENCES PRESENT` or `PARTIAL`
      is not a pass and goes to Jon.
12. (Jon) Approve and merge this runbook (docs-only) before the flip. **Flip window = chosen by Jon
    at the time (Q7 option 3); this runbook proposes no date.** The flip needs his **typed GO
    naming the window**. When he picks, avoid the Sunday R2 sitemap publisher timer (07:37Z on 20
    Dec and each Sunday) as a constraint. Also set a rollback owner; announce on #1312 and Api#231
    (Q-E decided, see the checkpoint table in step 14).
12a. (Jon announces; agents never do) **Api merge freeze (Q-D option 3):** from the typed GO until
    Jon declares the window closed (after the +24 h checkpoint is green, or on rollback completion
    plus the revert PR merged) **no Api PR merges**, including docs-only ones (each production
    `api` merge redeploys `main` and would overwrite a version rollback). Jon announces the freeze
    start and its lift on #1312 / Api#231; agents hold their Api merges and ask before any
    exception.

11b. **Podcast ids backfill ([#2018](https://github.com/cultpodcasts/RedditPodcastPoster/issues/2018)):
    PRE-FLIP step, after #1712 is merged and deployed, before the typed GO.** Hydrate dry run, then
    apply; `D1SearchReconcile` dry run, then `--write --allow-drift`. Each apply needs Jon. The
    exact commands are on the ticket.

**Phase E: the flip**

13. (Jon) Merge the Api flip PR (SP-4.2 / Api#231) setting production `searchPrimaryEngine: d1`
    and `searchD1Index: production`. **Merge = production deploy** via Workers Builds within about
    1-2 minutes (merging the flip PR deploys production `api` automatically). Needs in-conversation
    approval for that exact merge. An agent prepares the PR; Jon merges.
13a. (agent, checklist item) **Create the revert PR right after the flip PR has merged, never before.**
    Api squash-merges, so a revert branch cut from the flip branch has no diff against `main` once
    the flip is in, and merging it would leave `d1`. Steps, in section 6 "Revert PR": create it from
    the new `origin/main`, check the diff, then get it its `review-gate` at once. Leave it unmerged
    unless Jon runs rollback step R2.
14. (agent read, then Jon) Verify (section 5), checkpoints **+15 min, +1 h, +24 h, then daily for 7
    days (Q8 option 1)**, using Api `docs/search-post-flip-monitoring.md` (Api#402).
**Announcement and checkpoint table (Q-E option 2, decided).** Each step gets a GitHub comment on
the epic #1312 **and** on #1863; "notify Jon" is a push notification sent by the **Orchestrator
session, never by agents**. No public notice unless Jon asks later.

| Checkpoint | GitHub comment on #1312 and #1863 | notify Jon (Orchestrator) |
|------------|-----------------------------------|---------------------------|
| Typed GO (window named) | Yes | Yes |
| Flip merged and deployed | Yes | Yes |
| +15 min | Yes (V1-V9 result) | Yes |
| +1 h | Yes | Yes |
| +24 h | Yes | Yes |
| Daily x7 | Yes (one comment per day) | Yes (each day) |
| Any rollback (R1 to R4) | Yes at each step | Yes at each step |

15. (Jon) Merge website #704 (D1-only description clamp / pull-down; needs a main merge with three
    conflicting config files, a fresh visible verdict and label, then undraft) **only after the
    flip is verified**.

**Phase F: rollback, only if triggers fire** (section 6)

16. Close-out (Jon): record results on #1317 and Api#231, close SP-4.1/4.2/4.3 and G4. G5 (#1318,
    #1324, #1325, Api#233-235) stays parked until G4 is Done.

## 5. Verification (pass/fail)

Thresholds are the soak SLOs from Api `docs/search-shadow-soak.md` unless stated. After the flip
the shadow sampler no longer compares D1 with Azure, so SLO 1, 3 and 4 cannot be measured the same
way; use Api#402's post-flip queries.

| # | Check | Pass | Fail / trigger | Source |
|---|-------|------|----------------|--------|
| V1 | Smoke: a browse (subject filter), a short-link `id eq` lookup, a typed search, a facet request and a stale-client `podcastName` request return 200 with the Azure-shaped envelope (`@odata.count`, `@search.facets`, `value[]`) | All 200, shape-valid | Any non-200 or shape change | parity-evidence.md; Api#232 |
| V2 | Responses carry `@search.engine: d1` | Present | Absent or `azure` | PR #318 |
| V3 | **Phrase-first ranking (P6)** on production: exact title, exact AKA and quoted-phrase spot checks | Exact title/AKA is result #1; quoted phrases still phrases | Any exact title/AKA not first | #1317, Api#225, Api#401 |
| V4 | Availability, post-flip | 502/504 `UpstreamSearchError` at most 0.1% (soak SLO 2). Limit and window: Q11/Q12 | Above the agreed limit | search-shadow-soak.md |
| V5 | Latency, post-flip | D1 p95 at most the pre-flip Azure p95 baseline from the soak dashboard | Above baseline | SLO 1 |
| V6 | Drift / counts | `D1SearchReconcile --full` dry run drift at most 0.5% | Above 0.5% | SLO 3, 5 |
| V7 | Browse overlap with Azure | One-off manual comparison at +1 h (SLO 4 no longer measurable) | Systematic mismatch | SLO 4 |
| V8 | Typed coverage (P5) | Api#403 replay shows no empty-where-Azure-hit regressions | Systematic miss | P5 |
| V9 | Index freshness | A curator edit appears in D1 within the drip window | Not visible after one hourly Publisher run | sync-and-replication.md |

## 6. Rollback

**Q-D DECIDED by Jon, 17 Dec 2026 (option 3 = BOTH).** Rollback of the D1 flip is, in order:

1. **Redeploy the recorded previous production `api` Worker version immediately** (seconds; stops
   the bleeding), **THEN**
2. **merge the revert PR** (created just after the flip merged) so Api `main` matches (durable; without it the next Api
   `main` merge redeploys the D1-primary code and undoes step 1).

Also **freeze Api merges for the whole flip window** (step 12a). Nothing here has been run.

**Pre-flip record (Jon-only to act; agent reads):** the live version moves with every Api merge
(0d9a90cf at 16:56Z on 17 Dec; read-only re-read at about 18:25Z showed deployment 53a03503 at
18:22:30Z serving version **595851ab** at 100%, and Api merges since). **RE-READ at flip time**,
immediately before the typed GO is acted on, and write the id on Api#231 and #1317:

```
cf workers deployments list --worker api --per-page 3     # first item = live; read-only
cf workers versions list --worker api --per-page 5        # read-only; ids, created_on, bindings
npx wrangler deployments list --name api --json           # equivalent, last 10
npx wrangler versions list --name api --json              # equivalent, last 10
```

If any Api merge lands between recording and flipping, re-record. Never use the stale 83bd9822.

**Step 1 commands (Jon-only; UNVERIFIED by execution, help and docs only):**

```
npx wrangler rollback <previous-version-id> --name api -m "SP-4.2 D1 flip rollback" -y
# dashboard: Workers & Pages > api > Deployments > three-dot menu on the version > Rollback
```

`wrangler rollback [version-id]` (flags `--name`, `-m/--message`, `-y/--yes`, `--durable-objects-code-update-mode`)
creates a **new deployment at 100% of the chosen version**; from a split deployment it replaces both
versions. A `cf` equivalent is `cf workers deployments create --worker api` with a body of
`strategy: percentage` and `versions: [{version_id, percentage: 100}]` (flags `--strategy`,
`--bypass-deployment-checks`; exact body syntax UNVERIFIED, check `cf schema workers deployments
create`). `wrangler versions deploy <version-id>@100 --name api -y` is the other CLI route.
Prefer `wrangler rollback`: it is the documented rollback path.

**Facts and caveats:**

- **Speed:** Cloudflare says the change takes time to reach every location; typical Worker
  deployment propagation is seconds, but the actual time on `api` is UNVERIFIED (rehearse on
  `api-preview`, which is a rollback of the preview Worker and so is itself a preview deploy:
  Jon-only).
- **Workers Builds interaction:** production `api` auto-deploys on every Api `main` merge, so
  **the next merge overwrites the rollback**. That is why the freeze and the revert PR exist. The
  overwrite is strongly implied, not tested (UNVERIFIED).
- **Wrangler vars live in the version.** `searchPrimaryEngine` is a wrangler var, so a version
  redeploy restores the previous var value with the previous code (inferred; UNVERIFIED that the
  dashboard shows the old var after rollback). Resources (D1, KV, the `SEARCH` service binding)
  are **not** reverted by a rollback.
- **Blocks:** rollback is refused if a Durable Object class lifecycle changed, or a bound R2 / KV /
  queue no longer exists; the deployment API also blocks a rollback to an older version when a
  secret has changed (`--bypass-deployment-checks` overrides: ask Jon before using it). Only the
  100 most recent versions are rollback targets, and versions older than 30 days may be deleted.
  The `api` version number was 606 at 18:25Z, so a day-old target is well inside the limit.
- **Gradual deployment:** none is used on `api`; deployments are single-version 100%. A split
  deployment (two versions) is replaced by the rollback.
- Rollback needs a Cloudflare API token with Workers edit rights: Jon-only (agents never use
  tokens beyond the read-only listing already authorised).

**Revert PR (step 2).** An agent creates it **as soon as the flip PR has merged**, from the new
`origin/main`, in a free Api clone:

```powershell
& {
  Set-Location C:\Users\jonbr\source\repos\Api
  $flipPr = Read-Host 'Flip PR number'
  $sha = gh pr view $flipPr -R cultpodcasts/Api --json mergeCommit --jq .mergeCommit.oid
  if (-not $sha) { throw 'flip PR is not merged' }
  git fetch origin; if ($LASTEXITCODE) { throw 'git fetch failed' }
  git switch -c revert/d1-flip origin/main; if ($LASTEXITCODE) { throw 'git switch failed' }
  git revert --no-edit $sha; if ($LASTEXITCODE) { throw 'git revert failed' }
  git diff origin/main -- wrangler.jsonc
}
```

The diff must show production `searchPrimaryEngine` going from `"d1"` back to `"azure"`. If it does,
push the branch and open the PR (ready, not draft), saying it is the rollback and linking the flip PR.

**It cannot merge without `review-gate`.** Api `main` requires that status and enforces it for admins
too. So in the same step, straight after opening it: a reviewer (not the agent that made it) reads
the diff, waits for CI to pass, posts the visible verdict `Acceptable to merge on head <full sha>`
with its review text, and adds `review-acceptable`. Aim to have it green before the +15 min
checkpoint. Any new head (including an "update branch") needs the gate checked again. Until it is
green, the version rollback (R2) holds only while no Api PR merges.

If the version redeploy is unavailable, merge the revert PR alone (Workers Builds redeploys, about
1-2 minutes). Azure dual-write stays on until G5, so the Azure index is current. There is **no
automatic Azure fallback** after the flip: a D1 outage is 502/504 to users until Jon rolls back.

**Triggers (Jon decides; nothing auto-triggers):**

0. **HARD TRIGGER (Q11/Q12 option 1, decided): more than 5% of searches unavailable for 15 minutes
   in a row -> roll back immediately** (start R1 at once; do not wait for the daily check). **No alert
   is built** (Api `docs/search-post-flip-monitoring.md`): it is checked by hand with queries S6
   (searches) and S7 (errors) in that doc, by the rollback owner or an agent they name, at each
   checkpoint at least. Nothing watches in between. **Jon watches this trigger** (23 Dec); no cadence is
   decided. Those queries
   rely on field indexing that is unverified, so run them once during the re-soak. The
   availability limit to investigate beyond is 0.1% unavailable over a rolling 7 days.
1. V1, V2 or V3 fails on production (broken envelope, wrong engine, exact title/AKA not first).
2. Error rate above the limit (V4: 0.1% unavailable over a rolling 7 days, investigate), or a
   sustained burst of 502/504 (the 5% / 15 minute hard trigger above is the roll-back-now line).
3. D1 p95 above the recorded Azure baseline for the agreed window (V5), if Jon enforces it.
4. Drift above 0.5% that a reconcile cannot clear, or curator edits not reaching D1 (V9).
5. A user-visible regression Jon judges material (empty results where Azure had hits,
   `podcastName` failures per [known-bugs.md](./known-bugs.md) section 3, broken film search).

**Time-to-rollback target:** proposal for Jon: decide within 10 minutes of a trigger, rollback
deploy running within 15 (Q-D).

| Step | Action (all Jon-only) |
|------|--------|
| R1 | **First:** redeploy the recorded pre-flip `api` version (`wrangler rollback`, above) |
| R2 | **Then:** check the revert PR's `review-gate` is green on its head and merge it, so `main` matches; lift the freeze only after R4 |
| R3 | Announce the rollback and trigger (comments on #1312 and #1863 + notify Jon via the Orchestrator, Q-E); the Api merge freeze is already on |
| R4 | Confirm `@search.engine` is `azure` and V1 passes |
| R5 | Do **not** touch Azure indexers, the Azure index or FilmSearchPusher; no `D1SearchReconcile --rebuild` during an incident unless Jon decides it is the fix |
| R6 | Record the incident on #231 and #1317; keep D1 dual-write running |

Rollback does not need the provision-latch break-glass (a Worker var is not Functions infra). Do
not use `scripts/deploy-*.ps1` or touch `PROVISION_LATCH` (AGENTS.md).

## 7. Monitoring

- **Post-flip:** Api `docs/search-post-flip-monitoring.md` (Api#402, merged) is the monitor. The
  shadow sampler is skipped when primary is D1, so the soak dashboard and SLO 1/3/4 go blind; the
  `search` Worker lines (`search: d1 read`, `search: D1 failure`, with `attempts`, `retryCount`,
  `requestId`) and the `api` primary give-up lines are the signal.
- **Soak (re-soak phase):** dashboard `/docs/search-shadow-soak` on the api Worker (Auth0 docs
  session, `admin`); Analytics Engine dataset `search_shadow`; Observability saved queries `soak 1
  latency p95`, `soak 2 availability`, `soak 3 counts`, `soak 4 browse overlap`.
- **RPP:** weekly `D1SearchReconcile` (Sun 04:30 UTC) `D1 search reconcile:` lines; the console dry
  run `D1SearchReconcile --full` is the measurement until a timer run is seen to complete.
- **Availability basis (#1863):** timeouts are not SQL (1-row id lookups about 1 ms); they are lost
  between Worker and D1 in bursts. Q-B (SLO basis, sample rate: option 3, decided) and Q-C (hedge: option 1, decided) are Jon's
  decisions of 17 Dec 2026. The hedge is a second D1 read on a fresh session after about 1.5 s,
  first answer wins, **no Azure call** (the 24 Nov "no fallback" rule stands).

## 8. Data and consistency concerns

- **Freshness:** D1 is written beside Azure by the hourly Publisher drip (`_ts` lookback 180 min),
  the push mirror for curator edits (immediate) and an hourly failed-push retry queue. Weekly
  reconcile (Sun 04:30 UTC) repairs missed events and hard-deleted documents. Drift threshold for
  writing is 5%; the soak limit is 0.5%. Seconds of read-replica lag are accepted.
- **No production rebuild or `--write` reconcile in the flip window** without a separate Jon OK. A
  rebuild's swap timing must be proven on a production-sized preview index first; no such proof is
  known (UNVERIFIED), so the default is no rebuild in the window. The FTS tokenizer must not change
  during the window.
- **Films (HARD, AGENTS.md):** do **not** retire or clean up `FilmSearchPusher`, the
  `FilmSearchPush` library, `IFilmSearchPushWatermarkStore` / `FilmSearchPushWatermark` or
  `ModelType.FilmSearchPushWatermark` until search is on D1 **and films are indexed there**. The
  flip does not retire them. Films reach Azure only through that push, so any Azure index rebuild
  during the rollback window still needs the film push. Films are in D1 (72, 34 with
  `alternative_titles`); compare with Cosmos eligible films at step 11 (Cosmos count UNVERIFIED).
- **Azure kept warm:** dual-write and indexers stay on through the flip and rollback window.
  Retiring them is G5 (SP-5.1 #1324), out of scope.
- **Staging flag is separate:** #1834 (submitStaging) is not part of the D1 flip; keep it out of
  the window. Once that flag is on, watch App Insights Warning-level logs and 400 responses on
  `POST submit` for a non-curate token with no subject and record what fails (RPP #1866; Jon: "we
  can 400 for now, and see what fails"; to be added to `docs/staged-submissions.md` with the next
  docs touch).

## 9. Approval gates

| Gate | Approver |
|------|----------|
| Reject waiting run 50107167143; manual search-stack dispatch; approve `cloudflare-production` | Jon-only |
| Merge Api#318, Api#373, any hedge or sample-rate PR (each is a production `api` deploy) | Jon-only |
| Api#369 token rotation | Jon-only (agents never rotate or create credentials) |
| Merge the Api flip PR (= production deploy) | Jon-only, explicit in-conversation approval for that exact merge (Api#231) |
| Any production D1 write beyond the existing drip (`--write`, `--rebuild`) | Jon-only |
| Rollback decision and redeploy | Jon-only |
| Merge RPP #1712; website #704 | Jon-only |
| Closing #231 / #1317 / SP-4.x | Jon's instruction at the time |

## 10. Open decisions (Jon-only; not assumed)

Decided: **re-soak at least 3 green days on the new Worker**, started after Api#318 is merged. The
rules on what counts (decided 23 Dec) are in "Re-soak rule and dates" above.

DECIDED by Jon, 17 Dec 2026 (confirmed; no longer pending):

- **Q-B = option 3, BOTH:** availability is judged as the D1 unavailable rate over a rolling 7
  days, AND `searchShadowSampleRate` is raised 0.1 -> 0.3 (Api#408; merge = production deploy,
  Jon merges, before the re-soak clock starts).
- **Q-C = option 1, hedged D1 read only:** a second parallel D1 read when the first is slow, first
  answer wins; NO Azure fallback (Jon's 24 Nov rule stands). **The hedge PR is not started**: it
  builds on Api#318's `d1-read-retry.ts`, so it follows the Api#318 refresh and must land before
  the re-soak clock starts (merge = deploy, Jon merges).
- **Q-D = option 3, BOTH:** rollback = (1) redeploy the recorded previous production `api`
  version immediately, THEN (2) merge a revert PR so `main` matches; **plus a freeze on Api
  merges during the flip window.** The revert PR is opened by an agent the same hour, after the flip
  PR has merged (step 13a; one opened before would be empty after the squash merge), and NOT merged. The 10 / 15 minute targets remain a proposal; the CLI is to be
  rehearsed on `api-preview` (UNVERIFIED until then). See section 6.
- **Q1 = option 1:** the flip is production `api`'s `searchPrimaryEngine` azure -> d1, not
  `apihost`; merging the flip PR deploys `api` automatically.
- **Q7 = option 3:** Jon picks the flip date/window himself once the re-soak finishes. No date is
  proposed here. The flip needs his typed GO naming the window; avoid the Sunday R2 sitemap
  publisher timer (07:37Z on 20 Dec and each Sunday).
- **Q11 / Q12 = option 1:** post-flip availability limit is **0.1% of searches unavailable over a
  rolling 7 days** (investigate beyond it). **HARD ROLLBACK TRIGGER = sustained outage: more than 5%
  of searches unavailable for 15 minutes in a row -> roll back immediately** (section 6), without
  waiting for the daily check.
- **Q13 = option 1:** close the typed-search evidence gap with the Api#403 replay before the flip
  (step 11a) plus the raised sample rate during the re-soak (Q-B, Api#408).
- **Q-E = option 2:** announcements are GitHub comments on #1312 and #1863 at each step (typed GO,
  flip, +15 min, +1 h, +24 h, daily x7, any rollback) plus a push notification to Jon from the
  Orchestrator session (not agents) at each checkpoint; no public notice unless Jon asks. See the
  checkpoint table after step 14.
- **Q8 = option 1:** re-soak is at least 3 green days on the new Worker / FINAL config (after Api#408
  is deployed and any hedge lands); post-flip checks +15 min, +1 h, +24 h, then daily for 7 days
  ([search-post-flip-monitoring.md](https://github.com/cultpodcasts/Api/blob/main/docs/search-post-flip-monitoring.md)).

**OPEN (pending from Jon; no answers assumed):**

- Who builds the post-flip view (Api#402 exists; the monitoring-doc change is handled separately
  in the Api repo).
- **Q-F:** HCP token and the stale waiting run 50107167143 (reject it and use the manual
  dispatch; this runbook assumes yes); whether to merge Api#373 first.
- Whether an `api-preview` D1 soak is still wanted (Api#230 closed without one), and its length and
  pass rule (suggested 24 h, no 502/504 above 0.1%, ranking proof green).
- How often the hard rollback trigger is checked by hand (Jon watches it; section 6).
- **Api#369** HCP token-rotation A/B/C.

## 11. UNVERIFIED summary

- That approving run 50107167143 would be refused by the guard and that a manual dispatch passes
  and runs the full chain (read from the scripts; no run observed).
- Search Worker behaviour between the migration apply and the deploy.
- Whether every Api merge or only `api` paths trigger a production deploy (dashboard build-watch).
- The exact CLI and speed of a production `api` version rollback (command forms are from `--help`
  and Cloudflare docs; none was executed), the `cf workers deployments create` body syntax, that
  the next Workers Builds deploy overwrites a rollback (implied, not tested), that a rollback
  restores the old wrangler var value, whether the rollback is blocked by a changed secret on
  `api`, and the real propagation time.
- Whether Api#401 / Api#403 work against schema 4 or need 0005-0007.
- Cosmos film and per-kind counts versus D1; weekly reconcile outcomes and drift.
- `d1SearchProductionEnabled` history; G1/G2 ticket comment history.
- Whether Jon's local unpushed 14 Dec merge of main in the Api clone still exists.
- Why the review gate did not carry acceptance on merge-from-main tips (#1712, Api#373).
- Whether Api#369's token rotation must precede the manual apply.
