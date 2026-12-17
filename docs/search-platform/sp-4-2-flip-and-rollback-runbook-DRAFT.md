# SP-4.2 production flip and rollback runbook (DRAFT)

> **DRAFT. NOT APPROVED. NOTHING HAS BEEN EXECUTED.**
> This is planning text for Jon's review, drafted 17 Dec 2026 for
> [Api#231](https://github.com/cultpodcasts/Api/issues/231) (SP-4.2, still Blocked by SP-4.1 /
> [Api#230](https://github.com/cultpodcasts/Api/issues/230)). It authorises no Worker deploy, no
> production engine switch, no Azure Search change and no production write. Every production step
> below is **Jon-only**: no agent performs or approves any of them. Where the existing docs are
> silent the text says `UNKNOWN: needs Jon/doc source` with a question; no mechanism has been
> invented.

Sources read: [README.md](./README.md), [agent-handoff.md](./agent-handoff.md),
[switchover-plan.md](./switchover-plan.md), [sync-and-replication.md](./sync-and-replication.md),
[known-bugs.md](./known-bugs.md), [../search-platform-epic.md](../search-platform-epic.md), RPP
#1316 / #1317 / #1323, Api#230 / #231, Api PR #318 (body), and Api `docs/search-shadow-soak.md`
(read from Api `main`; the Api clone was not touched).

## 0. The switch mechanism has moved on from "swap apihost"

The epic, the switchover plan and the Api#231 body all describe the flip as "swap `env.apihost`",
with rollback "flip back to the Azure URL". The SP-4.1 PR (Api PR #318, **open, draft, unmerged**)
implements something different: wrangler **vars** on the api Worker, parsed in `src/searchEngine.ts`.

| Var | Values | Production (today) | Preview (PR #318) |
|-----|--------|--------------------|-------------------|
| `searchPrimaryEngine` | `azure` / `d1` | `azure` | `d1` |
| `searchD1Index` | `production` / `preview` | `production` | `production` |

Per the PR body: when primary is `d1`, Azure is **not called** and there is **no Azure fallback**;
each D1 attempt has a 3000 ms in-code timeout (`SEARCH_PRIMARY_TIMEOUT_MS`, not an env var), one
retry on timeout / thrown binding call / 5xx, then 504 (timeout) or 502 (other) as
`UpstreamSearchError` stamped `@search.engine: d1`. The `SEARCH` service binding to the production
`cultpodcasts-search` Worker is required on every env. The PR's own rollback for preview is "set
`searchPrimaryEngine` back to `azure` on `env.preview` and push or merge so Workers Builds
republishes api-preview (or redeploy `--env preview`)". The PR states "Azure `apihost` is unchanged".

This runbook therefore assumes the flip is `searchPrimaryEngine: azure -> d1` on the production
`api` Worker, and rollback is the reverse. **That is an inference from PR #318, which is unmerged
and could still change.** See open question Q1.

## 1. Preconditions checklist

Nothing below is ticked on Jon's behalf; "Status" is what the linked evidence says on 17 Dec 2026.

| # | Precondition | Status | Evidence / what is unmet |
|---|--------------|--------|---------------------------|
| P1 | **G0 parity baseline** | Met (historical) | [parity-evidence.md](./parity-evidence.md): analyzer 0.01% residual miss; week of 13,070 real shapes, 0 in-corpus misses (8 Nov 2026 baseline) |
| P2 | **G1 production engine** (dedicated D1, Sessions API, service binding, admin upsert/delete, shape nits, proxy error forwarding) | UNKNOWN: needs Jon/doc source | The G1 gate ticket status was not read for this draft. Q2 |
| P3 | **G2 sync** (dual-write, weekly reconcile, shadow rebuild) | Code shipped; production switch UNKNOWN | `d1SearchProductionEnabled` is "default false until Jon's OK" ([sync-and-replication.md](./sync-and-replication.md)); soak prerequisite requires it on. Whether it is on in production is not stated in the docs read. Q3 |
| P4 | **G3 soak (#1316)** | **Accepted by Jon, option A, 16 Dec 2026** | #1316 comment 2026-12-16T23:58Z: dashboard "Soak passed: 8 green days in a row" (updated 23:57Z 16 Dec); 10-15 Dec all Pass; 10 and 11 Dec "Pass, close" on single 0.09% errors. Rule in Api `search-shadow-soak.md` is 7 consecutive days, so 8 meets it. Children SP-3.1 Api#228, SP-3.2 #1323, SP-3.3 Api#229, SP-3.4 Api#334 all closed. The issue itself still reads OPEN in the text fetched; the Done move is not verified here |
| P5 | **Thin typed-search sample caveat** | **Unmet as evidence; recorded by Jon** | Typed-search shadow samples were 5, 5, 2, 1 (and 1 on the last day). Api `search-shadow-soak.md` expects about 7 text lines a day at the 10% rate, and says Api#348 stays open until that rate is seen. The soak therefore proves browse/filter equivalence (about 93.7% of traffic is subject filters, 1.5% free text) and says little about free-text coverage. See section 6 for a mitigation to decide |
| P6 | **G4 phrase-first ranking in the production engine (#1317 / SP-1.8 Api#225)** | **UNMET as proof** | Api#225 is CLOSED, but its comments (read) contain only the 16 Nov requirement, not evidence. Jon's 16 Dec note says G4 "still requires exact-title/alias phrase-first ranking proven in the production engine". Required proof: unquoted exact title and exact `alternativeTitles` (AKA) query returns that document **first**, run against the **production** search Worker/index (not the demo, not a harness-only run); quoted searches still behave as phrases (e.g. `"hannah w."`). Harness cases were to be added on SP-1.8 ([parity-evidence.md](./parity-evidence.md) line 100). Q4 |
| P7 | **SP-4.1 (Api#230)** merged and preview soaked | **UNMET** | Api PR #318 open, draft, review-gate stale for the new head per its own body; merge order "this PR first, then #336". SP-4.1 asks to "Soak" preview; no preview-soak result exists yet. SP-4.2 is formally Blocked by it |
| P8 | **SP-4.3 (Api#232)** stale-client `podcastName` | Closed | Resolution text not read; confirm the production engine's field map is what shipped. Q5 |
| P9 | **Explicit production deploy approval in-conversation** | UNMET (by design) | Api#231: "Explicit user deploy approval required in-conversation." Agents never flip; Jon does |
| P10 | **FilmSearchPusher / films in D1** | See section 7 | Films must be in D1 before the flip, or film search regresses |
| P11 | **Provision latch clear** | UNKNOWN: needs Jon | AGENTS.md: a failed provision sets `PROVISION_LATCH`, which blocks package-only deploys. Not read for this draft. Does not apply to Worker deploys per the docs read, but confirm for any Functions change in the flip window. Q6 |

## 2. Roles and gates

Every production step is **Jon-only**. Agents may prepare evidence, read dashboards that Jon
exposes, and draft text; they must not run `npm run deploy`, edit production wrangler vars, run
`D1SearchReconcile --write`, or merge Api PR #318.

Gate order (from [switchover-plan.md](./switchover-plan.md)): G3 accepted (done) -> SP-4.1 merged and
preview soaked -> P6 proof -> Jon's explicit go for each step below.

## 3. Ordered flip steps (all Jon-only)

| Step | Who / where | Action | Source status |
|------|-------------|--------|---------------|
| F0 | Jon | Choose a flip window (low traffic) and a rollback owner. Time-of-day guidance: UNKNOWN: needs Jon/doc source. Q7 | n/a |
| F1 | Jon | Merge Api PR #318 (SP-4.1) so `searchPrimaryEngine` / `searchD1Index` exist. Merge to `main` publishes **api-preview** via Workers Builds; **production `api` is not deployed by merge** (`docs/workers-builds-deploy.md`, per `search-shadow-soak.md`) | Documented |
| F2 | Jon | Preview soak on api-preview with `searchPrimaryEngine=d1`. Duration and pass rule for this preview phase: UNKNOWN: needs Jon/doc source (Api#230 says only "Soak"). Q8 | Gap |
| F3 | Jon | **P6 proof**: run exact-title and exact-AKA unquoted queries and quoted-phrase queries against the production engine; record results on #1317 | Required by Jon, 16 Nov and 16 Dec |
| F4 | Jon | Pre-flight snapshot (no writes): run `D1SearchReconcile --full` as a **dry run** and read `drift x.xx%` (pass <= 0.5%); note the Azure vs D1 document counts and per-kind counts (episode, TV episode, news, film). Record on #1316/#1317 | Documented (`search-shadow-soak.md` section 5) |
| F5 | Jon | Record the current production `searchPrimaryEngine` value and the exact commit/version of the production `api` Worker (so rollback has a known-good target). How to read the deployed version/vars in production: UNKNOWN: needs Jon/doc source. Q9 | Gap |
| F6 | Jon | In Api, set production `searchPrimaryEngine` to `d1` (production `searchD1Index` stays `production`) and deploy production `api` with `npm run deploy` (the documented manual deploy path; merging alone does not deploy `api`) | Inferred from PR #318 + soak doc; Q1 |
| F7 | Jon | Decide the fate of the shadow sampler: with primary `d1` the PR skips shadow sampling. Keep `searchShadowEnabled` as is (PR behaviour), so no Azure-vs-D1 comparison runs after the flip. Whether to keep any Azure comparison: UNKNOWN. Q10 | PR body |
| F8 | Jon | Run verification (section 4) immediately, then at the checkpoints given there | Section 4 |
| F9 | Jon | If any rollback trigger fires, execute section 5 | Section 5 |
| F10 | Jon | If verification holds for the agreed observation period, record the result on #1317 and #231. Azure dual-write stays **on** until G5 | switchover-plan.md "Keep Azure dual-write until G5" |

Do **not** start G5 work (retire Azure index / hourly indexer, SP-5.1 #1324) in this runbook.

## 4. Verification (pass/fail)

Thresholds are the soak SLOs from Api `docs/search-shadow-soak.md` unless stated. After the flip
the shadow sampler no longer compares D1 against Azure, so SLO 1, 3 and 4 (which need both
engines) **cannot be measured the same way**; see Q10/Q11. Thresholds that remain measurable are
marked "post-flip".

| # | Check | Pass | Fail / trigger | Source |
|---|-------|------|----------------|--------|
| V1 | Smoke: a browse (subject filter), a short-link `id eq` lookup, a typed search, a facet request return 200 with the Azure-shaped envelope (`@odata.count`, `@search.facets`, `value[]`) | All 200 and shape-valid | Any non-200 or shape change | parity-evidence.md; PR #318 stamp `@search.engine: d1` |
| V2 | Responses carry `@search.engine: d1` | Present on production responses | Absent (flip did not take) or `azure` | PR #318 |
| V3 | **Phrase-first ranking (P6)** on production: unquoted exact title and exact AKA rank first; quoted phrase searches still phrases | Exact title/AKA is result #1 for each tested query | Any exact title/AKA not first | #1317, Api#225 |
| V4 | Availability, post-flip | Upstream error rate (502 / 504 `UpstreamSearchError`) at most 0.1% of searches (the soak SLO 2 limit, `slo.d1Unavailable` <= 0.001). Whether the same number is the right post-flip limit, and over what window: Q12 | Above 0.1% over the agreed window | search-shadow-soak.md SLO 2 |
| V5 | Latency, post-flip | D1 p95 <= the pre-flip Azure p95 recorded from the soak dashboard (SLO 1 intent: D1 p95 <= Azure p95). Record the Azure p95 baseline before F6 | D1 p95 above that baseline | SLO 1; Q11 for how to measure |
| V6 | Result counts / drift | `D1SearchReconcile --full` dry run drift <= 0.5% (weekly); counts within max(2, 0.1%) of Azure while Azure is still dual-written (SLO 3 is >= 99% of samples) | Drift > 0.5% | SLO 3, 5 |
| V7 | Browse overlap with Azure | >= 95% of browse samples have >= 9 of top-10 ids equal (SLO 4). Not measurable once shadow is skipped; one-off manual comparison of a browse set is the substitute | Below 95% | SLO 4; Q10 |
| V8 | Typed-search coverage (P5 mitigation) | A hand-built list of real typed queries (taken from production `searchLog` `query.mode = "search"` lines) returns sensible results and 0 empty-where-Azure-hit regressions | Any systematic miss | P5 caveat; Q13 |
| V9 | Index freshness | A document edited by a curator appears in D1 within the drip window (writes are immediate via the push mirror; drip lookback is 180 minutes, retry queue hourly) | Edit not visible after one hourly Publisher run | sync-and-replication.md |

Checkpoints: immediately after F6 (V1-V3), then at time points UNKNOWN: needs Jon/doc source
(suggest +15 min, +1 h, +24 h; Q7). The 7-day-soak convention suggests judging V4-V6 daily for
the first week; this is a suggestion, not a documented rule.

## 5. Rollback

**Mechanism (inferred, Q1):** set production `searchPrimaryEngine` back to `azure` and deploy
production `api` (`npm run deploy`). This is the same shape as PR #318's documented preview
rollback. Azure dual-write stays on until G5, so the Azure index is current and need not be
rebuilt. There is **no automatic Azure fallback** after the flip: a D1 outage becomes 502/504 to
users until Jon rolls back.

**Triggers (Jon decides; nothing here auto-triggers).** Roll back if any of these holds, measured
after the flip:

1. V1, V2 or V3 fails on production (broken envelope, wrong engine, or exact title/AKA not first).
2. Upstream error rate above 0.1% over the agreed window (V4), or any sustained burst of 502/504
   `UpstreamSearchError`.
3. D1 p95 above the recorded Azure baseline for the agreed window (V5), if Jon chooses to enforce
   SLO 1 post-flip.
4. Drift above 0.5% that a reconcile cannot clear (V6), or evidence that curator edits are not
   reaching D1 (V9).
5. A user-visible regression Jon judges material (empty results where Azure had hits, stale-client
   `podcastName` failures per [known-bugs.md](./known-bugs.md) section 3, broken film search).

**Time-to-rollback target:** UNKNOWN: needs Jon/doc source. No document states one. Proposal for
Jon to accept or change: decide within 10 minutes of a trigger being observed and have the rollback
deploy running within 15 minutes, with the deploy itself bounded by the duration of `npm run deploy`
(not documented here). Q14.

**Rollback steps (all Jon-only):**

| Step | Action |
|------|--------|
| R1 | Announce rollback decision (channel UNKNOWN, Q15) and note the trigger and time |
| R2 | Set production `searchPrimaryEngine=azure`; deploy production `api` |
| R3 | Confirm `@search.engine` is `azure` and V1 passes |
| R4 | Re-enable shadow sampling if it was changed in F7 (`searchShadowEnabled` per the soak doc; changes need the same manual deploy) |
| R5 | Do **not** touch Azure indexers, the Azure index or FilmSearchPusher. Do not run `D1SearchReconcile --rebuild` during an incident unless Jon decides it is the fix (a rebuild has its own swap-back, sync-and-replication.md) |
| R6 | Record the incident on #231 and #1317; keep D1 dual-write running so the next attempt starts fresh |

Rollback does not require the provision-latch break-glass: it is a Worker var change, not Functions
infrastructure. Do not use `scripts/deploy-*.ps1` or touch `PROVISION_LATCH` (AGENTS.md).

## 6. Monitoring queries and dashboards (named in the docs)

From Api `docs/search-shadow-soak.md`:

- **Dashboard page:** `/docs/search-shadow-soak` on the api Worker (Auth0 docs session, token must
  carry `admin`). Shows SLO values, samples, streak. Reads Workers Analytics Engine dataset
  `search_shadow` on `api` (`search_shadow_preview` on api-preview). Needs the Analytics API token
  setup in that doc; until set, it answers 503 "Not configured". Post-flip the sampler is skipped
  when primary is D1, so this page will **stop receiving samples**: Q11.
- **Workers Observability saved queries (api Worker, `message = "search shadow"`):**
  `soak 1 latency p95`, `soak 2 availability`, `soak 3 counts`, `soak 4 browse overlap`.
- **Application Insights (RPP):** the weekly timer `D1SearchReconcile` (Sundays 04:30 UTC) logs
  `D1 search reconcile:` lines; the doc's Kusto query reads `Outcome`, `Drift`, `Missing`, `Stale`,
  `Orphans`. The doc notes a full pass may not finish within the 4.5-minute budget; the console
  dry run `D1SearchReconcile --full` is the measurement until a timer run is seen to complete.
- **Search Worker lines:** `search: d1 read`, `search: D1 failure` carry `attempts` and
  `retryCount` (note: Workers Observability indexes only their names, per the doc's Known limits).
- **Post-flip lines:** PR #318 logs primary D1 give-ups with `requestId` and `attempts`. The
  Observability query for these is not defined in the docs read: Q12.
- **P5 mitigation to decide:** typed searches reach the handler at about 70 a day against about
  1,000 browse/short-link lookups. Options for Jon: (a) accept the caveat; (b) before the flip,
  replay a captured set of production typed queries through preview D1 vs Azure (the 8 Nov replay
  method in parity-evidence.md) and report overlap; (c) temporarily raise `searchShadowSampleRate`
  on production (a manual deploy) to get text samples before flipping. Each is a Jon decision (Q13).

## 7. Data and consistency concerns

- **Freshness:** D1 is written next to Azure by the hourly Publisher drip (`_ts` lookback 180
  min), the push mirror for curator edits (immediate), and an hourly failed-push retry queue.
  Weekly reconcile (Sun 04:30 UTC) repairs missed events and hard-deleted documents. Drift
  threshold for writing is 5% (`d1Search:Reconcile:DriftThreshold`); the soak limit is 0.5%.
  Seconds of read-replica lag are accepted (read replication `auto`, Sessions API).
- **Do not run a production rebuild or `--write` reconcile as part of the flip** without a
  separate Jon OK. A rebuild's swap timing "must be proven on a production-sized preview index
  before the first production rebuild" (sync-and-replication.md); whether that proof exists is
  UNKNOWN (Q16). A rebuild is the tokenizer-change path; the FTS tokenizer must not change during
  the flip window.
- **Films (HARD, AGENTS.md):** `FilmSearchPusher`, the `FilmSearchPush` library,
  `IFilmSearchPushWatermarkStore` / `FilmSearchPushWatermark` and `ModelType.FilmSearchPushWatermark`
  must **not** be retired, deleted or cleaned up until search is on D1 **and films are indexed
  there**. The flip does not retire them. Films reach Azure only through that push (Azure Free has
  no spare data source), so after a flip Azure's film documents stop being the served index, and
  any Azure index rebuild during the rollback window still needs the film push. Before the flip,
  Jon should confirm films are present in production D1 (the drip covers films, per the
  sync-and-replication.md drip row) and compare the D1 film count to Cosmos eligible films (F4).
  #1408 (schedule the film push) is CLOSED. Film `alternativeTitles` (e.g. "Father's House" ->
  Faderhuset, RPP #1431) must be in the D1 schema/projection and covered by P6 proof.
- **Post-epic gaps** that must be in the production engine, not only the 8 Nov demo
  ([README.md](./README.md)): guests and full descriptions, `alternativeTitles`, identity ids
  (`imdbId`, `tmdbId`, `tvdbId`). Q2 asks Jon to confirm G1/G2 coverage.
- **Azure kept warm:** Azure dual-write and indexers stay on through the flip and rollback window
  so rollback has a current index. Retiring them is G5 (SP-5.1 #1324), out of scope here.
- **Stale clients:** a client sending `podcastName` that the D1 engine's field map does not
  accept could receive a 400 where Azure tolerated it ([known-bugs.md](./known-bugs.md) 3, SP-4.3
  closed): verify in V1.

## 8. Comms and approval gates

| Gate | Approver |
|------|----------|
| Merge Api PR #318 | Jon-only |
| Production `searchPrimaryEngine` change and `api` deploy | Jon-only, explicit in-conversation approval for that exact deploy (Api#231, README hard rule 2) |
| Any production D1 write beyond the existing drip (`--write`, `--rebuild`) | Jon-only |
| Rollback decision | Jon-only |
| Moving cards, closing #231 / #1317 | Per Jon's instruction at the time |
| Stakeholder / user comms | UNKNOWN: needs Jon/doc source (Q15) |

## 9. Open questions for Jon

1. **Q1 Mechanism.** Is the production flip `searchPrimaryEngine: azure -> d1` on the production `api` Worker (per Api PR #318), and rollback the reverse with `npm run deploy`? The epic and Api#231 still say "apihost" / "Azure URL"; should they be reworded?
2. **Q2 G1/G2 coverage.** Are guests, full descriptions, `alternativeTitles` and identity ids confirmed in the production D1 index, and are G1/G2 gate tickets Done?
3. **Q3** Is `d1SearchProductionEnabled` currently on in production (the soak prerequisite)?
4. **Q4 Phrase-first proof (P6).** Api#225 is closed with no evidence in its comments. What counts as proof (which queries, which environment, who runs them), and where is it recorded?
5. **Q5** Which SP-4.3 resolution shipped (engine field map or alias)?
6. **Q6** Is `PROVISION_LATCH` clear, and does the flip involve any Functions/bicep change at all?
7. **Q7** Preferred flip window and post-flip checkpoints (suggested: +15 min, +1 h, +24 h)?
8. **Q8** Preview soak length and pass rule for SP-4.1 (the ticket says only "Soak").
9. **Q9** How do you read the currently deployed production `api` version and vars, so rollback has a recorded known-good target?
10. **Q10** After the flip the PR skips shadow sampling. Do you want any continuing Azure comparison (for example a short post-flip shadow of Azure against D1), or accept that SLO 3 and 4 stop being measured?
11. **Q11** The soak dashboard stops receiving samples once primary is D1. Do you want a post-flip dashboard or saved query (the Observability query for 502/504 `UpstreamSearchError` and p95 is not defined in the docs read)?
12. **Q12** Post-flip availability limit and window: reuse the 0.1% soak SLO, and over what window (minutes, hours)?
13. **Q13** Typed-search caveat (P5): accept, replay captured typed queries on preview, or raise the production shadow rate before flipping?
14. **Q14** Time-to-rollback target (proposal in section 5: decide within 10 min, deploy running within 15 min).
15. **Q15** Where are flip and rollback announced, and to whom?
16. **Q16** Has a rebuild swap been proven on a production-sized preview index? (Only matters if a rebuild is needed in the window.)

## 10. UNKNOWN list (summary)

Mechanism confirmation (Q1), G1/G2 status (Q2/Q3), phrase-first proof definition (Q4), preview soak
rule (Q8), how to read the deployed production version (Q9), post-flip monitoring queries
(Q11/Q12), time-to-rollback target (Q14), comms channel (Q15), checkpoint times (Q7).
