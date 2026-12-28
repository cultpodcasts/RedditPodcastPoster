# SP-4.2 production flip and rollback runbook (DRAFT)

> **DRAFT. NOT APPROVED. THE FLIP HAS NOT HAPPENED.**
> For Jon's review ([Api#231](https://github.com/cultpodcasts/Api/issues/231), SP-4.2). It authorises
> no Worker deploy, no migration, no engine switch, no Azure Search change, no flag change and no
> production write. Every production step is **Jon-only** unless a step says an agent may run it on
> Jon's typed go. Anything not verified is marked **UNVERIFIED**.

Updated 27 Dec 2026 (late) from GitHub only (tickets, pull requests and workflow runs), for Jon's 27 Dec
decisions on the soak, the burst overload, the waiting search changes and the order of #2018 (section 11).
No production system was queried for this update.

**28 Dec:** the Api#525 rows and steps below were updated for [Api#540](https://github.com/cultpodcasts/Api/pull/540)
and its preview load test. The other rows are as of 27 Dec.

## 1. State on 26 and 27 Dec 2026

| Item | State | Source |
|------|-------|--------|
| `searchPrimaryEngine` | `azure` in production and preview; `searchD1Index` `production`; production `searchShadowSampleRate` 0.3 | Api `main` `wrangler.jsonc` |
| Production `search` Worker | Version `8a018449`, commit `34801c0`, deployed 23 Dec 22:27Z (it replaced `e7d19596`, deployed 17:04Z) | `search-stack` run [51450042611](https://github.com/cultpodcasts/Api/actions/runs/51450042611) log. That it is still the live version is UNVERIFIED |
| D1 search schema | 7 (migrations 0001-0007). `0008_release_year_only.sql` is on Api `main`, not applied. It is applied by the deploy that carries the Api#525 fix (step 2) | Runs and Api `main` |
| **Queued search deploys** | Run [51606462443](https://github.com/cultpodcasts/Api/actions/runs/51606462443) (`2cacb25`) is **waiting** for `cloudflare-production` approval; run [52153622515](https://github.com/cultpodcasts/Api/actions/runs/52153622515) (`7d4d5ce`, has 0008 and Api#528) is pending behind it. Neither has the rest of the Api#525 fix. **Approve neither.** Jon, 27 Dec: the waiting search changes now ship **with** the Api#525 fix, before the flip, and one green day covers both (this replaces 26 Dec's "after the switch") | `gh`; Jon |
| Re-soak | **Passed** (Jon, 27 Dec): 24, 25 and 26 Dec green by the agreed rule. 20-26 Dec: 7 unavailable of 59,645 samples (0.01%). The dashboard shows 26 Dec as failed because it judges each day alone | [#1317](https://github.com/cultpodcasts/RedditPodcastPoster/issues/1317) |
| Burst overload ([Api#525](https://github.com/cultpodcasts/Api/issues/525)) | **Open, required before the flip.** 26 Dec 18:52 UTC: all 7 of that day's unavailable samples (0.11% of 6,338) were D1 overload during a burst of long typed searches. [Api#528](https://github.com/cultpodcasts/Api/pull/528) (merged 27 Dec, not in production) is a partial fix. Jon, 27 Dec: a limit on how many long searches run at once, shared by all copies of the Worker; a held-back search waits its turn, about 15 seconds at most; 28 Dec: "Cap starts". **Built in [Api#540](https://github.com/cultpodcasts/Api/pull/540) (draft, not merged, not in production; head `c4068f5` on 28 Dec):** a search of 3 or more searched words is long; 2 read D1 at once; 4 start in any 10 s; a held one waits up to 15 s, then gets 503. Preview load test, 90,000 synthetic documents, 28 Dec, **run on the earlier head `c832aa8` (long meant 4 or more words), not repeated for 3 words**: no D1 overload; bursts of 7 all answered; a burst of 14 got 8 answers and 6 busy replies ([figures](https://github.com/cultpodcasts/Api/issues/525#issuecomment-8135298343)). In that test 7 three-word searches at once, then not limited, all timed out. Searches of 1 and 2 words are still not limited | Api#525, Api#540, #1317 |
| Podcast ids ([RPP#1712](https://github.com/cultpodcasts/RedditPodcastPoster/pull/1712)) | Merged 23 Dec | `gh` |
| Podcast ids backfill ([#2018](https://github.com/cultpodcasts/RedditPodcastPoster/issues/2018)) | Dry runs done 25 Dec (below). **No apply approved.** Jon, 27 Dec: one show first, check it, then the rest | #2018 |
| D1 timeouts | Hedged read merged ([Api#440](https://github.com/cultpodcasts/Api/pull/440)); arrival and read lines matched (56 and 56, no D1 failures) after the 23 Dec 17:04Z deploy; [#2000](https://github.com/cultpodcasts/RedditPodcastPoster/issues/2000) and [#1863](https://github.com/cultpodcasts/RedditPodcastPoster/issues/1863) closed | Tickets |
| D1 push on save ([RPP#2134](https://github.com/cultpodcasts/RedditPodcastPoster/pull/2134)) | **Merged 26 Dec 12:15Z.** Needs no search Worker redeploy. That it is deployed is UNVERIFIED | `gh` |
| website [#704](https://github.com/cultpodcasts/website/pull/704) (description clamp) | Merged 23 Dec, before the flip. Deployed build UNVERIFIED | `gh` |
| Year-only news releases ([Api#478](https://github.com/cultpodcasts/Api/pull/478), [RPP#2103](https://github.com/cultpodcasts/RedditPodcastPoster/pull/2103)) | Both merged 25 Dec. The live search Worker (schema 7) rejects `releaseYearOnly` with a 400, so **no news report or film is dated by year only** until 0008 and its Worker are deployed, which is now before the flip (step 2; [#1694](https://github.com/cultpodcasts/RedditPodcastPoster/issues/1694), [#2131](https://github.com/cultpodcasts/RedditPodcastPoster/issues/2131)) | PR bodies |
| Phrase-first proof, typed replay | **Not run** | #1317 |

### #2018 dry runs, 25 Dec (nothing written; `main` at `95eba83f`)

| Run | Result |
|-----|--------|
| Hydrate (`HydrateEpisodePodcastProjections`, no `--apply`) | 6,506 podcasts scanned; **93,466 episodes** would be saved |
| `D1SearchReconcile`, no `--write` | D1 90,505 rows, eligible 90,479, missing 0, stale 56,257, **orphans 26**, not built 0, **drift 62.19%** |

The reconcile reported an incremental scan from 23 Nov 2026 and listed no orphan ids, so whether the
known stub `b8d5f452-3c79-4a7c-ad34-eb365b7b9a7f` is among the 26 is not confirmed. **The drift gate before the flip
(P7: at most 0.5% and no orphans) is not met today.** This was an incremental scan; only a `--full`
run counts for the gate (step 5). The hydrate apply writes about 93,000 Cosmos items; the reconcile write
also removes the orphan rows from D1. Each apply needs Jon; run the reconcile dry run again after them.

## 2. How the flip reaches production

- The flip is production `api`'s **`searchPrimaryEngine`** changing `azure` -> `d1` (not `apihost`,
  whatever older ticket text says), with `searchD1Index: production`.
- **Production `api` deploys on every merge to Api `main`** (Workers Builds). Merging the flip PR
  *is* the deploy, within minutes, so the merge needs Jon's explicit approval for that exact merge.
- For the same reason, **a version rollback is overwritten by the next Api merge** unless `main` is
  reverted or merges are frozen (strongly implied, not tested: UNVERIFIED).
- With `d1` primary there is **no Azure call and no Azure fallback**, and the shadow sampler stops. What a
  caller waits depends on the length of the search, once Api#540 is deployed (step 2, before the flip):
  - **1 and 2 words:** each D1 attempt has a 3000 ms timeout (`SEARCH_PRIMARY_TIMEOUT_MS`) and one retry, then
    504 (timeout) or 502 `UpstreamSearchError` with `@search.engine: d1`.
  - **3 or more words:** one attempt of 20 s; a timeout is not sent again. A search that waits 15 s for its
    turn is answered **503** with `x-search-busy` and `retry-after`, which is not sent again either.

## 3. Preconditions

| # | Precondition | State |
|---|--------------|-------|
| P1 | Parity baseline (G0) | Met ([parity-evidence.md](./parity-evidence.md), 8 Nov) |
| P2 | Sync content (G1 / G2) | Met on a 17 Dec read; counts have moved since (25 Dec: 90,505 rows) |
| P3 | Search Worker deployed with the hedge | Met (`8a018449`). Step 2 replaces that version |
| P4 | Re-soak: 3 consecutive green days | **Met** (Jon, 27 Dec, by the rolling 7-day availability rule). The Worker deployed for Api#525 needs one green day of its own (P12) |
| P5 | Typed-search evidence | **Unmet.** Text was 9 samples on 24 Dec and 121 over 18-24 Dec. The replay (step 4) is the mitigation |
| P6 | Phrase-first ranking proven in production data ([#1317](https://github.com/cultpodcasts/RedditPodcastPoster/issues/1317) / Api#225) | **Unmet.** Not run |
| P7 | **Drift gate** (separate from the soak): podcast ids filled and D1 reconciled (#2018), then a **`--full`** reconcile dry run with at most 0.5% drift and no orphans | **Unmet.** Applies not approved |
| P8 | SP-4.1 ([Api#318](https://github.com/cultpodcasts/Api/pull/318)) and SP-4.3 | Met |
| P9 | This runbook approved | **Unmet** (draft) |
| P10 | Jon's approval of the flip merge | **Unmet** (by design) |
| P11 | Alert for the 15-minute rollback trigger ([Api#503](https://github.com/cultpodcasts/Api/issues/503)) deployed, and a test notification has reached Jon | **Met** (28 Dec). Monitor **D1 search: visitor searches failing** (threshold above 0.05) is created, enabled and emails Jon; its query runs without error, and it cannot fire until D1 is primary. Email delivery was proven with a temporary monitor on the same `Analytics` dataset (not the query of the real monitor), since deleted ([Api#503](https://github.com/cultpodcasts/Api/issues/503) comments) |
| P12 | The burst overload is fixed ([Api#525](https://github.com/cultpodcasts/Api/issues/525)): a burst like 26 Dec's no longer gets a D1 overload error or a D1 timeout, with figures on the ticket (the limit's own busy 503 is by design; how many are acceptable is Jon's decision, section 12; Api#525's done-when still says no 503); the fix is deployed together with the waiting search changes; then **one green day** on that Worker (section 5) | **Unmet.** Api#540 passed a preview load test but is not merged or deployed; the preview test predates the 3-word threshold; the reproduction has not been run after a deploy (needs Jon's approval) |

Api#231 records the unblock condition as: the green days, #2018 done, and Jon's approval. Jon added on
26 Dec that drift is its own gate (P7) and that the alert (P11) comes before the flip, and on 27 Dec that
the burst overload fix (P12) does too.

## 4. Steps left, in order

Every "agent" step is read-only or a pull request that is not merged.

1. **Jon:** approve neither queued search deploy (section 1). Decide whether to approve the
   #2018 applies.
2. The 3-day soak passed (P4). What is left before the flip is [Api#525](https://github.com/cultpodcasts/Api/issues/525) (P12):
   1. **Agent:** finish [Api#540](https://github.com/cultpodcasts/Api/pull/540) (built; draft on 28 Dec). It also
      changes the wait in the `api` Worker: once it is deployed, a search of 3 or more words gets one 20 s attempt
      and a timeout or busy 503 is not sent again (section 2). The website has no timeout or retry on `/search`. The shadow
      sampler and MCP `search_docs` are unchanged.
   2. **Jon:** merge it (every Api merge also deploys production `api`). Its search deploy adds a Durable
      Object (`LongSearchGate`, migration `v1`): **after that deploy the search Worker cannot be rolled back to
      a version from before it.** No Terraform change.
   3. **Jon:** reject or cancel every older queued search-stack run, then approve the run for the newest
      `main` that has the fix. That one deploy applies the D1 migration `0008_release_year_only` and
      the waiting search changes. The production deploy and the migration each need Jon's approval when
      they run. This runbook gives neither.
   4. **Agent:** record the new Worker version and commit on #1317; the proof and replay use them
      (section 6). Then, **only on Jon's approval**, run a bounded burst reproduction against the deployed
      Worker and post the figures on Api#525.
   5. **Jon:** wait for one complete green day on that Worker (section 5). Read the note there on shadow
      samples of long searches first: the limit itself can turn the day red.
3. **Jon:** after step 2's deploy, run the phrase-first proof (section 6); post the result on #1317 and Api#225.
4. **Jon, or an agent on a typed go naming the run:** typed replay (section 6).
5. #2018, in two approvals (Jon, 27 Dec: one show first, check it, then the rest).
   - **5a. One show.** Jon types this in the session that runs production work:

     > Approve R2018-20261227-ONESHOW: pick one show with at most 50 lagging episodes; run
     > HydrateEpisodePodcastProjections --podcast-id for it as a dry run, then with --apply; after the next
     > hourly publish, check read-only that show's rows in production D1 for the Spotify and YouTube ids;
     > report the show, the counts and any episode whose removed flag changed. No other show and no
     > reconcile write.

     This runbook does not give that approval.
   - **5b. The rest,** only after Jon has seen 5a's report and approved again: the hydrate apply for all
     shows, then `D1SearchReconcile --write --allow-drift --full`, then a **`--full`** reconcile dry run.
     The last is the drift gate (P7): at most 0.5% drift and no orphans. The commands on the ticket need
     `--full` added. Without it, the run after a successful write only checks for stale rows changed since
     that write, so it can pass while older rows are still wrong.

   Do not run these inside the flip window.
   **Side effects of the full hydrate apply** (from the code, not tried): about 93,000 episodes get a new
   change time. The hourly Publisher looks back 180 minutes, so about three runs would each try to push
   them all to D1, and Azure's indexer is expected to re-read them, while Azure is still the fallback.
   Whether either finishes in its time limit is UNVERIFIED. Watch both before going on.
6. **Done (28 Dec):** the alert's monitor, **D1 search: visitor searches failing**, is created and email delivery
   to Jon is proven (P11). What it checks is under "Outage alert" in Api
   [`docs/search-post-flip-monitoring.md`](https://github.com/cultpodcasts/Api/blob/main/docs/search-post-flip-monitoring.md).
7. **Jon:** approve and merge this runbook.
8. **Jon:** pick the window (avoid the Sunday 07:37Z sitemap publisher), name a rollback owner, type
   **GO** naming the window; announce on [#1312](https://github.com/cultpodcasts/RedditPodcastPoster/issues/1312)
   and Api#231.
9. **Jon:** freeze Api merges (nothing enforces this; tell every agent and session) from the GO until the window is closed (the +24 h check is green, or the
   rollback and revert PR are done). Docs-only PRs included.
10. **Jon:** check the rollback can run: Wrangler is signed in with Workers edit rights on the
    machine to be used (`npx wrangler whoami`), or the dashboard is signed in.
    **Agent:** record the live `api` version (the rollback target) immediately before the flip; write
   it on Api#231 and #1317. Read it again if anything merges.
   ```
   cf workers deployments list --worker api --per-page 3     # first item = live
   cf workers versions list --worker api --per-page 5
   ```
11. **Agent:** open the flip PR (top-level `vars` in `wrangler.jsonc`: `searchPrimaryEngine: d1`,
    `searchD1Index: production`). The same PR must change `tests/search-primary.spec.ts`
    ("leaves production on Azure / production index"), which requires production to be `azure`; without
    that the required `test` check fails. The revert restores both. **Jon merges it.**
12. **Agent:** straight after that merge (never before: Api squash-merges, so an earlier revert branch
    is empty), open the revert PR (section 8) and get `test` and `review-gate` green. Leave it unmerged.
    Do not go past the +15 min check until both are green.
13. **Agent reads, Jon judges:** verify (section 7) at **+15 min, +1 h, +24 h, then daily for 7
    days**. Each checkpoint and any rollback gets a comment on #1312 and #1863; the Orchestrator
    session (not other agents) sends Jon a notification. No public notice unless Jon asks.
14. **Jon:** record results on #1317 and Api#231 and close SP-4.x. Azure stays on until SP-G5.
15. **Jon:** approve no further search-stack run until the first day's check (+24 h) has passed. The
    changes that were waiting, including `0008_release_year_only`, already shipped in step 2.

## 5. Re-soak

**The Api#525 deploy (Jon, 27 Dec):** **one green day** on the Worker that carries the fix and the waiting
search changes is required before the flip. This replaces "at least 3 consecutive green days on the new
search Worker" **for this fix only**. The day is a complete UTC day after the deploy, and the other
rules below apply to it. The 3-day rule that follows is the one the soak already passed.

**Shadow samples once Api#540 is deployed.** The sampler's code and its 1.5 s and 5 s timeouts are unchanged, but
its samples of searches of 3 or more words now take turns at the same limit as other long searches. A sample held
back past a timeout is recorded as unavailable, and each sample that starts uses one of the 4 starts in 10 s. So the
green day can go red because of the limit, with D1 healthy. As the rule stands those samples count. Before approving
the deploy, Jon decides how to read them (section 12). On a red day, check whether the unavailable samples are long
searches with timeouts and no D1 overload error, and report that; do not drop them from the count without Jon's say.

Rule (Jon, 17 and 23 Dec; **passed on 27 Dec**, P4):

- At least **3 green days, consecutive**, on the new search Worker and final config; after a breach
  the count restarts from the breach's **fix**. Day 1 is 24 Dec UTC.
- D1 availability is judged over a **rolling 7 days**, at most 0.1% unavailable, counted as it
  stands (samples from before 24 Dec included while the window holds them).
- Browse requests with no sort order **stay** in SLO 4.
- Jon watches the 5% / 15 minute rollback trigger.

A green day: SLOs 1-4 met with at least 200 samples and 50 browse samples. **Drift does not stop a day
counting as green** (Jon, 26 Dec), although the Api soak doc lists it as SLO 5; drift is the separate
gate P7. The dashboard's green-day streak also counts days before 24 Dec, which do not count. Any Api merge redeploys `api`; any `workers/search` deploy changes the code under test.

Jon can read the dashboard at <https://api.cultpodcasts.com/docs/search-shadow-soak> (admin sign-in).
The same figures from the Analytics Engine SQL API, with an **Account Analytics: Read** token (not run;
cut down from `soakQueries` in Api `src/searchShadowSoak.ts`):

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

Per complete day: `samples` >= 200 and `browseSamples` >= 50, else no verdict;
`countWithin/countSamples` >= 0.99; `browseOk/browseSamples` >= 0.95; `d1P95` <= `azureP95`;
`rolling7` <= 0.1% (`since24` is information only).

## 6. Proof and replay

Both run the search code **in the Api checkout** over production D1 through a read-only adapter, so
they need the Api clone free, a **D1 read** token, and the checkout at the **deployed** commit. `main`
can move past it, so the block asks for the commit and the Worker version recorded in step 2, checks that
commit out and goes back afterwards. Neither block has been run.

### Phrase-first proof (step 3)

```powershell
& {
  Set-Location C:\Users\jonbr\source\repos\Api
  $was = git branch --show-current
  try {
    if (git status --porcelain -- workers/search) { throw 'workers/search has edited or untracked files' }
    git fetch origin; if ($LASTEXITCODE) { throw 'git fetch failed' }
    $commit = Read-Host 'Deployed search Worker commit (step 2)'
    git switch --detach $commit; if ($LASTEXITCODE) { throw 'git switch failed' }
    Remove-Item workers\search\harness\out\live-proof.* -ErrorAction SilentlyContinue
    Remove-Item Env:SEARCH_LIVE_FILM_LIMIT, Env:SEARCH_REPLAY_INPUT, Env:SEARCH_REPLAY_LIMIT, Env:SEARCH_REPLAY_K -ErrorAction SilentlyContinue
    $env:SEARCH_RANKING_LIVE = '1'
    $env:CLOUDFLARE_ACCOUNT_ID = Read-Host 'Cloudflare account id'
    $env:SEARCH_LIVE_D1_ID = 'f3d9b5b2-7cfd-4194-8a85-e22d36aab42d'
    $env:SEARCH_LIVE_CONFIRM = $env:SEARCH_LIVE_D1_ID
    $env:SEARCH_LIVE_WORKER_VERSION = Read-Host 'Deployed search Worker version (step 2)'
    $env:CLOUDFLARE_API_TOKEN = Read-Host 'API token (D1 read)' -MaskInput
    npm run search:ranking:live
  } finally {
    Remove-Item Env:CLOUDFLARE_API_TOKEN -ErrorAction SilentlyContinue
    if ($was) { git switch $was }
  }
}
```

Pass needs all of these in `workers/search/harness/out/live-proof.md` (a zero exit alone is not
evidence: a missing variable skips the test and still exits 0):

- the file exists and its `Generated:` time is this run;
- `Search schema_version: 8` (7 would mean step 2 has not happened);
- `Verdict: no failing case (N to review)`;
- `Film cases: X of X films run` with X above 0;
- each `review` row looked at by a person.

It proves the engine code over production data, not the deployed bytes, so the smoke check (V3)
still applies after the flip.

### Typed replay (step 4)

- [`sp-4-2-replay-smoke-input.jsonl`](./sp-4-2-replay-smoke-input.jsonl): 70 catalogue queries with
  no Azure ids. Its verdict is `INCONCLUSIVE` and is **never a pass**; it only shows the token and
  harness work.
- The real input is not prepared. **Export now:** how long the logs are kept has not been checked. In Workers Observability, Worker `api`, filter
  `message = "search shadow"` and `queryKind = "text"` from 24 Dec, export as `export.json` into the
  private notes folder and convert there (tried on made-up events only). **Shadow lines stop at the
  flip and logs expire, so export before it.** Input and report hold real typed text: never git or
  GitHub; post only counts and the verdict.
- **Sorted and later-page searches are left out** (`orderby` set, or `skip` above 0). The replay sends only
  `search`, `filter` and `top`, so it always gets relevance-ordered page 1, and Azure's ids for another list
  would show as a false divergence.

```powershell
Get-Content export.json -Raw | ConvertFrom-Json | ForEach-Object { $_ } | ForEach-Object {
  $e = $_.source ?? $_
  if ($e.message -eq 'search shadow' -and $e.queryKind -eq 'text' -and $e.azure.status -eq 200 -and -not $e.azure.error -and -not $e.orderby -and -not $e.skip) {
    $o = [ordered]@{ query = $e.queryText }
    if ($e.filter) { $o.filter = $e.filter }
    $o.expectedTopIds = @($e.azure.topIds | Where-Object { $_ })
    $o | ConvertTo-Json -Compress -Depth 4
  }
} | Set-Content replay-input.jsonl
```

Run it with the proof block, changing three things: before `Set-Location`, set
`$env:SEARCH_REPLAY_INPUT` to the full path of the `.jsonl` file and do not remove it; delete
`workers\search\harness\out\replay-report.*` instead of the proof report; run
`npm run search:replay:live`. **Pass:** `replay-report.md` from this run says `no divergence`.
`INCONCLUSIVE`, `DIVERGENCES PRESENT` or `PARTIAL` goes to Jon. Say on #1317 if the set is thin.

## 7. Verification after the flip

The soak dashboard goes blind once D1 is primary; use Api
[`docs/search-post-flip-monitoring.md`](https://github.com/cultpodcasts/Api/blob/main/docs/search-post-flip-monitoring.md)
(queries S1-S9).

| # | Check | Pass |
|---|-------|------|
| V1 | Browse, `id eq` lookup, typed search, facets, stale-client `podcastName` | All 200, Azure-shaped (`@odata.count`, `@search.facets`, `value[]`) |
| V2 | `@search.engine` | `d1` |
| V3 | Exact title, exact AKA, quoted phrase | Exact title/AKA first; phrases still phrases |
| V4 | 502/504 `UpstreamSearchError`, and 503 busy (`x-search-busy`) | 502/504 at most 0.1% over a rolling 7 days. Busy 503 also counts as unavailable (any status of 500 or above); its acceptable rate is Jon's decision (section 12) |
| V5 | D1 p95 | At most the recorded pre-flip Azure p95 (not like for like, see below) |
| V6 | `D1SearchReconcile --full` dry run | Drift at most 0.5% |
| V7 | Browse compared with Azure by hand at +1 h | No systematic mismatch |
| V8 | Typed replay (run before the flip) | `no divergence` |
| V9 | A curator edit | Visible in D1 after one hourly Publisher run |

**V5 and the soak are not like for like.** The Azure path caches answers at the edge for 10 minutes;
the D1 path has no cache in the `api` Worker. After the flip D1 takes every search, none from that
cache, not the 30% shadow sample, so the soak has not tested that load.
The monitoring doc also still calls the D1-primary path unmerged; it merged on 23 Dec
([Api#318](https://github.com/cultpodcasts/Api/pull/318)).

## 8. Rollback (nothing here has been run)

Decided (Q-D, 17 Dec): **both**, in this order.

| Step | Action (Jon only) |
|------|-------------------|
| R1 | Redeploy the recorded pre-flip `api` version (seconds): `npx wrangler rollback <previous-version-id> --name api -m "SP-4.2 D1 flip rollback" -y`, or dashboard: Workers & Pages > api > Deployments > the version > Rollback |
| R2 | Check the revert PR's `review-gate` is green on its head and merge it, so `main` matches |
| R3 | Comment the rollback and its trigger on #1312 and #1863; notify Jon via the Orchestrator |
| R4 | Confirm `@search.engine` is `azure` and V1 passes; then lift the freeze |
| R5 | Do not touch Azure indexers, the Azure index or FilmSearchPusher; no `D1SearchReconcile --rebuild` during an incident unless Jon decides it is the fix |
| R6 | Record the incident on Api#231 and #1317; D1 dual-write stays on |

**Noted 26 Dec, for Jon at approval:** merging the revert (back to `azure`) is enough to undo the flip
on its own, in about 1-2 minutes; R1 is the faster extra step. The order above stands unless Jon
changes it.

Caveats for R1 (from Cloudflare documentation, not tried on `api`): vars are part of the version, so
the old `searchPrimaryEngine` should come back with it; D1, KV and service bindings are not reverted;
rollback can be refused after a Durable Object lifecycle change or a removed binding, and a changed
secret needs `--bypass-deployment-checks` (ask Jon). Rollback needs a token with Workers edit rights.
This concerns the `api` Worker. The `search` Worker cannot be
rolled back past Api#540's Durable Object migration once that is deployed (step 2.2); fix forward instead.
It is not Functions infrastructure: do not use `scripts/deploy-*.ps1` or touch `PROVISION_LATCH`.

**Revert PR** (step 12; agent, in a free Api clone):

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

The diff must show production `searchPrimaryEngine` going from `"d1"` to `"azure"`. Push, open the PR
ready for review, and have a reviewer who did not make it post the verdict on the head at once: Api
`main` requires `review-gate`, for admins too.

**Triggers (Jon decides; nothing fires automatically):**

0. **Roll back at once:** more than 5% of searches unavailable for 15 minutes in a row. The alert
   (monitor **D1 search: visitor searches failing**, Api#503, precondition P11) emails Jon and rolls nothing back; queries S6
   and S7 show the figures. The alert can fire on an outage of little more than 5 minutes (at least 10
   searches in 15 minutes, a failure in each 5-minute slice; Jon, 26 Dec: keep it), so **check search is
   still failing before rolling back**. Quiet hours are not covered.
1. V1, V2 or V3 fails.
2. 502/504 above 0.1% over 7 days (investigate), or a sustained burst. Busy 503s count too: any status of 500 or
   above is unavailable in the outcome data, so they feed the alert and the 5% trigger (0) as well. A wave of
   long searches can fire it with D1 healthy; check the status codes before rolling back.
3. D1 p95 above the Azure baseline, if Jon enforces it.
4. Drift above 0.5% that a reconcile cannot clear, or curator edits not reaching D1.
5. A user-visible regression Jon judges material (empty results where Azure had hits,
   `podcastName` failures per [known-bugs.md](./known-bugs.md) section 3, broken film search).

## 9. Data and consistency

- D1 is written beside Azure by the hourly Publisher run (180 minute `_ts` lookback), the push mirror
  for curator edits and an hourly failed-push retry. The weekly reconcile (Sunday 04:30 UTC) is a dry
  run unless `Reconcile:Write` is set.
- No production rebuild or `--write` reconcile inside the flip window without a separate OK. Do not
  change the FTS tokenizer during the window.
- **Films (AGENTS.md, HARD):** keep `FilmSearchPusher`, `FilmSearchPush`,
  `IFilmSearchPushWatermarkStore` / `FilmSearchPushWatermark` and `ModelType.FilmSearchPushWatermark`.
  Films reach Azure only through that push, so an Azure rebuild in the rollback window still needs it.
- [RPP#2134](https://github.com/cultpodcasts/RedditPodcastPoster/pull/2134) (merged 26 Dec) also pushes films,
  news reports and TV episodes to D1 when a curator saves them. Until it is deployed (UNVERIFIED) they
  arrive only with the hourly run. Year-only ones are rejected by the search Worker until step 2's deploy.
- Azure dual-write and indexers stay on through the flip and rollback window (retiring them is SP-5.1,
  out of scope). There is no automatic fallback: a D1 outage is 502/504 until Jon rolls back.
- Keep the `submitStaging` flag flip (RPP #1834) out of the window.

## 10. Approval gates

Jon only: approving any `cloudflare-production` run (before the flip, only the search-stack run that carries the Api#525 fix; no other until the flip's first day's check has passed); applying a D1 migration; merging any Api PR
during the soak or window (each deploys production `api`); HCP token rotation (Api#369); any
production write beyond the existing hourly run (`--apply`, `--write`, `--rebuild`); merging the flip
PR; rollback; closing Api#231 and SP-4.x.

## 11. Decisions made

| Ref | Decision |
|-----|----------|
| Q-B | Availability over a rolling 7 days; shadow sample rate 0.3 |
| Q-C | Hedged D1 read only; no Azure fallback |
| Q-D | Rollback by version **and** revert PR; freeze Api merges in the window |
| Q1 | The flip is `searchPrimaryEngine`, not `apihost` |
| Q7 | Jon picks the window after the re-soak; no date is proposed here |
| Q8 | 3 green days on the new Worker and final config; checks at +15 min, +1 h, +24 h, daily x7 |
| Q11 / Q12 | 0.1% unavailable over 7 days; roll back at more than 5% for 15 minutes |
| Q13 | Typed replay before the flip |
| Q-E | GitHub comments on #1312 and #1863 plus an Orchestrator notification |
| 26 Dec, drift | "Separate flip gate": drift does not stop a soak day being green; it is its own check before the flip |
| 26 Dec, search deploys | "After the switch": flip the soaked Worker; apply the newer version later. **Replaced on 27 Dec** |
| 26 Dec, alert | "Build the alert first": Api#503 is a flip precondition; Jon still decides any rollback |
| 26 Dec, alert delivery | "Email is enough" (Api#503): an email alert is enough for a search outage, overnight included |
| 27 Dec, soak | The soak passed by the rolling 7-day availability rule (#1317) |
| 27 Dec, burst overload | [Api#525](https://github.com/cultpodcasts/Api/issues/525) is required before the flip: a shared limit on long searches, held-back searches wait about 15 seconds at most |
| 28 Dec, burst overload | "Cap starts": also limit how many long searches may start in any 10 seconds, and count 4-word searches as long |
| 28 Dec, burst overload | "Limit 3-word too": 3-word searches take turns as well (relayed by the Orchestrator; Api#540 `c4068f5`; not yet recorded on Api#525) |
| 27 Dec, soak for the fix | "B, one green day on the fixed search Worker before the switch" |
| 27 Dec, search deploys | "A, ship the waiting search changes with the burst fix, one green day covers both" |
| 27 Dec, #2018 order | One show first, check it, then run the rest; the rest needs a second approval |

## 12. Open decisions (Jon)

- **Busy 503s:** what rate is acceptable for P12, V4 and the triggers. At most 4 long searches start in any 10 s
  (24 a minute) across all users, now counting 3-word searches, so more searches can be refused than the preview
  test showed. Real traffic has not been measured against this.
- **Shadow samples on the green day** (section 5): count held-back samples as unavailable, leave them out, or give
  the sampler longer timeouts before the deploy.
- **Searches of 1 and 2 words** are not limited. They have not been burst-tested on their own.
- The bounded burst reproduction after Api#540 is deployed (step 2.4).
- **#2018 applies:** the one-show approval (step 5a), then the approval for the rest.
- Whether a preview D1 soak is still wanted (Api#230 closed without one).
- Api#369 HCP token rotation.
- Alert delivery: which address.
- Whether to load-test D1 at full search volume before the flip (see section 7;
  Api `docs/search-d1-load-test.md`).

## 13. UNVERIFIED

- That `8a018449` is still the live search Worker, and the live `api` version.
- That Api#540's limit holds on the production database: it was load-tested on preview only, with synthetic text,
  and before 3-word searches were limited.
- Current drift and orphan count after 25 Dec; per-kind and film counts against Cosmos.
- The version rollback: command, speed, restored vars, and that the next merge overwrites it.
- That RPP#2134 is deployed.
- That Cloudflare Monitors (beta) is on the plan and accepts the alert's query and email destination.
- That D1 copes with all search traffic with no cache in front of it.
- That the hourly Publisher and Azure's indexer cope with the hydrate apply.
- The proof and replay blocks, and the replay conversion against a real log export.
- That no Api merge other than an `api` path deploys production (dashboard build-watch settings).

Sources: [switchover-plan.md](./switchover-plan.md), [sync-and-replication.md](./sync-and-replication.md),
[known-bugs.md](./known-bugs.md), [../search-platform-epic.md](../search-platform-epic.md), RPP #1312,
#1317, #1863, #2018; Api#231.
