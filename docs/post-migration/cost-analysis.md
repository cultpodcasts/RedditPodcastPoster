# Post-migration cost analysis

Operational notes for hourly indexing cost and wall-clock after the Cosmos split-container migration. Keep the **next step** named at the bottom.

## Parallel Indexer passes (#1560)

App setting `indexer__ParallelPasses`: `Off` (default / absent), `OddHours`, `All`.

- **Absent = Off** — no bicep / `run_provision` required to ship dark.
- `IndexIdProvider` reads the setting and returns `ParallelPasses` on its response; `HourlyOrchestration` must not read configuration (Durable replay).
- When parallel is on, both of the hour's Indexer activities are scheduled before either is awaited; results merge via `IndexerContextMerge`.
- **YouTube-enabled hours** (`hourUtc % 3 == 0`) stay sequential with log `reason='youtube-hour'`: `IYouTubeQuotaUsageTracker` is a singleton per Flex instance (same-instance accumulate is safe under its lock), but Durable may land the two activities on different workers — each would hydrate the same Cosmos baseline and last-write-wins on absolute `FlushToCosmosAsync`. Prefer sequential YouTube hours over a delta flush until a safer store exists.
- Log line: `HourlyOrchestration parallel-passes='…' mode='…' reason='…' hour-utc='…'`.
- Soak (Jon only — do not flip from agents): stage A `OddHours` 3 days — **24** parallel odd non-YouTube runs (8/day × 3; odd YouTube hours 3/9/15/21 stay sequential with `reason='youtube-hour'`), plus 12 even sequential controls/day × 3; then stage B `All` 7 days. Queries and pass/fail criteria: GitHub issue #1560 and [indexing-app-insights-queries.md](../indexing-app-insights-queries.md) § Parallel-passes soak.

Baseline before #1560 (7 days to 26 Nov 2026): even-hour Indexer wall p50 289 s / p95 404 s; odd-hour p50 149 s / p95 270 s. Spotify 429s: zero.

## Cosmos DB backup cost (#1948 / #1952)

Cost Management, 21 Nov to 20 Dec 2026 (Jon's screenshots): total £22.68, of which Cosmos DB £10.02.

- **Backup Data Stored: about £0.20/day, flat, about £6/month (~60% of the Cosmos line).** Live Data Stored is about nothing (backup is roughly 20x live data).
- **1M RUs: about £3/month and falling.**

The account `cultpodcasts-db` (RG `automateddata`, UK South, serverless) was on the portal-set **Periodic** policy: `backupIntervalInMinutes` 240, `backupRetentionIntervalInHours` 168, `backupStorageRedundancy` Geo (not in bicep). `Infrastructure/cosmos-db.bicep` now declares **Continuous, tier `Continuous7Days`**.

- Docs: the 7-day continuous tier is not charged for backup storage (30/35-day are; restore is always charged, one-off per restore). Expected saving: up to the ~£6/month backup meter. The actual saving is **unverified** until the first bills after the migration; if the meter does not fall, check #1937 (no-op writes) and the tier on the account.
- Periodic -> Continuous is one-way. Periodic restores need a support request; continuous restores are self-service into a new account (7-day window).
- The provision run succeeded, so serverless accepts continuous backup. The exact restore price is unverified.
- Continuous backups stay in the account's own region (locally redundant; zone redundant where zones are enabled) and this cannot be changed. The account has one region, so losing the region loses these backups too, where the old Periodic policy was geo-redundant. Jon accepted this (24 Dec 2026).
- CosmosDbDownloader dumps stay the real backup and are the only copy outside the region, so take them regularly.

## No-op write skip (#1937, #2165)

Playable and parent saves that change nothing are no longer written. The saving is **not yet measured**: after a deploy, the `PlayableWriteProbe` Warning line gives skipped saves (`noop`) and the RU of writes per Indexer activity. Against it, TV episode, news report, film and parent saves now pay a point read.

## Next step

After the migration completes, run a restore drill into a throwaway account (Jon's call; a restore costs a little) and record the result on #1948. Then the parallel-pass soak below. Restored containers keep their TTL settings and can expire items: restore with `--disable-ttl True`.

Soak `indexer__ParallelPasses` (OddHours → All) and decide whether to leave All on; do not tune Spotify/Apple rate limits in place if 429s appear — roll back to Off and report on #1560.
