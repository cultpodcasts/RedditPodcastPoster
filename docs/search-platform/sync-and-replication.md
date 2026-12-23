# Search sync, weekly reset, and read replication

## Today (Azure)

| Path | Mechanism | Fate |
|------|-----------|------|
| Hourly pull | Azure Search indexer ← Cosmos `_ts` watermark | **Retire** (Azure-only) |
| Push on mutation | `SearchIndexerService.MergeOrUpload` / `Delete` | **Keep** — retarget at D1 |

## Target: drip + weekly safety net

### Drip (in-week amends)

Existing push call-sites POST batches to an authenticated search Worker admin route:

```json
{ "upserts": [ /* CompactSearchRecord-shaped docs */ ], "deletes": [ "id", "…" ] }
```

Worker applies one `db.batch()`:

- `INSERT … ON CONFLICT DO UPDATE` / `DELETE`
- FTS external-content triggers keep the index in step
- `modified_at` guard ignores stale replays (reorder/retry safe)
- Upserted row visible to the next query — no downtime

Transport: shared-secret header (like today’s `api-key`) or Auth0 M2M. Prefer landing on
the api Worker then **service binding** to the search Worker (avoids Bot Fight Mode on
public hostnames). The Functions are production only, so they hold production secrets only.

Expected volume: tens of mutations/hour — far below any batching threshold.

### Writer credentials (SP-2.5, #1460)

The Functions call the api Worker's `POST /search/admin/docs` with an Auth0 **M2M** token for the
dedicated `search-index-writer` app in the **prod** Auth0 tenant (Api#284/#285, Terraform in the Api
repo). There are only production Functions, so they know only the **production** D1 index; the
staging tenant's writer app and the preview D1 index are never used by the Functions (Jon, 17 Nov 2026).
The credentials reach bicep from Key Vault with `az.getSecret`, like `Auth0-ClientId`/`Auth0-ClientSecret`:

```mermaid
flowchart LR
  TF["Api repo auth0-stack.yml<br/>terraform output (prod)"] -->|"Jon, once"| KV["Key Vault<br/>SearchIndex-Writer-*"]
  KV -->|"functions.bicepparam<br/>az.getSecret"| BICEP["functions.bicep<br/>d1Search__*"]
  BICEP --> FN["api / indexer app settings"]
```

| Endpoint | Auth0 tenant | Key Vault secrets | Switch (`functions.bicepparam`) |
|----------|--------------|-------------------|-------------------------------|
| `api__Endpoint` (Key Vault `Api-Endpoint`, the Bot Fight bypass host) | prod (`auth.cultpodcasts.com`) | `SearchIndex-Writer-ClientId`, `SearchIndex-Writer-ClientSecret` | `d1SearchProductionEnabled` (default **false** until Jon's OK) |

- **One-time setup (Jon; done 17 Nov 2026):** the two Key Vault secrets in the management
  vault (`AZURE_KEYVAULT_NAME`), `SearchIndex-Writer-ClientId` and `SearchIndex-Writer-ClientSecret`,
  hold the prod `search-index-writer` client's id and secret from the Api repo's Auth0 Terraform output
  (workspace `cultpodcasts-auth0`, outputs `client_id` and `client_secret`). Like every other
  `az.getSecret`, provision fails if they are missing.
- **Rotation / rebuilt client:** update the two secrets, then re-run *Provision and Deploy* with
  `run_provision`. App settings only change when provision runs.
- With the switch off (the default), the settings are present but nothing is sent; Azure indexing is
  unaffected either way.

### Managed identity instead of Auth0 (#1918)

When `entra:Scope` starts with `api://`, the api and indexer Functions send a Microsoft Entra token from their
user-assigned managed identity (`ManagedIdentityCredential`) instead of an Auth0 token: this writer
(`/search/admin/docs`, inventory, rebuild; app role `SearchIndex.Write`) and hero curation
(`POST` and `GET hero-curation/episodes`; app role `HeroCuration.Write`). Those are all the api Worker
calls the Functions make with a machine token. The Worker half is Api#441
(`docs/entra-machine-writers.md` there). Any other value (`off`, empty, absent) means Auth0, exactly as described
above. Azure.Identity caches the token in memory; no token is persisted.

| App setting (`api`, `indexer`) | Source |
|------------------------------|--------|
| `entra__Scope` | Key Vault secret `Entra-ApiScope` through `functions.bicepparam` (`api://{appId}/.default`, or `off`) |
| `entra__ManagedIdentityClientId` | `functions.bicep`, from the existing user-assigned identity |

- **No fallback:** with an `api://` scope, a token failure is logged at Warning (`Api Worker token: the managed
  identity could not get an Entra token`) and the call fails as an Auth0 failure would. A 401 is not retried.
- **Consoles** (`D1SearchReconcile`, `Index`, `SubmitUrl`, ...) never use managed identity; they stay on Auth0.
- The Auth0 settings and Key Vault secrets stay for the off switch and the consoles.

#### Key Vault secret

It must exist **before** this change is merged: the merge runs provision, a missing secret fails it, and a failed
provision sets `PROVISION_LATCH`, which blocks later package-only deploys
([deployment.md](../deployment.md) § Provision latch). Key Vault cannot hold a blank value.

```powershell
# Switched on
az keyvault secret set --vault-name cultpodcasts-deployment --name Entra-ApiScope --value 'api://<appId>/.default'
# Switched off (merge or roll back without Entra)
az keyvault secret set --vault-name cultpodcasts-deployment --name Entra-ApiScope --value off
```

App settings only change when provision runs, so after changing the secret run *Provision and Deploy* with
`run_provision`.

#### Switch on, in order

1. Register the api Worker's Entra app with app roles `SearchIndex.Write` and `HeroCuration.Write`, and assign
   both to the identity `user-assigned-identity-data-owner`. Do this before the Functions first ask for a token: a
   managed identity token is cached for up to 24 hours with the roles it was issued with.
2. Set the Worker secrets `entraTenantId`, `entraAudience` and `entraWriterClientId`, and deploy Api#441.
3. Set `Entra-ApiScope`, then merge (first time) or run *Provision and Deploy* with `run_provision`.
4. Verify: the api Worker's logs show `entra.accepted` with the role and route after the next search push and the
   next hero promotion. The Functions' Warning `Api Worker token source ...` should name managed identity, but it
   does not prove the Worker accepted a token, and nor does a successful write (Auth0 callers log the same).

#### What a bad window costs, and rollback

If the scope is on while the Worker, secrets or role assignments are not ready, the calls get 401 or 403 (or no
token):

- search pushes are queued and retried, and abandoned after 10 sends (at least 22 h 35 min), leaving the weekly
  reconcile to repair D1;
- hero promotions made during it are **not queued and are lost**;
- X posting ranks without the hero list.

Roll back by setting `Entra-ApiScope` to `off` and running *Provision and Deploy* with `run_provision`.

### As built (SP-2.1, #1321)

Code: `Class-Libraries/RedditPodcastPoster.EntitySearchIndexer/D1Search/`. Azure is untouched; D1 is written
**next to** it, never instead of it.

```mermaid
flowchart LR
  subgraph Functions
    P["Indexer Publisher (hourly)<br/>RunIndexer (Azure pull) → homepage → D1 drip<br/>(drip runs even if Azure fails)"]
    E["EpisodeSearchIndexerService<br/>(Api curator edits, consoles)"]
  end
  P -->|"_ts ≥ now − 3 h, 4 containers"| CF[D1SearchChangeFeed]
  E -->|"same episodes it pushes to Azure"| W
  CF --> W["D1SearchIndexWriter<br/>≤100 upserts / ≤1000 deletes per request<br/>1 retry on 429/5xx/network<br/>no retry on a Cloudflare challenge"]
  W -->|"Entra (entra:Scope) or Auth0 M2M token"| PA["api__Endpoint → POST /search/admin/docs → cultpodcasts-search"]
```

| Path | What | Why |
|------|------|-----|
| **Drip** (`D1SearchChangeFeed`, Publisher) | Every episode, TV episode, news report and film whose Cosmos `_ts` is in the last `d1Search:DripLookbackMinutes` (180): eligible → upsert, excluded → delete | The Azure **pull** indexers (and the FilmSearchPusher) are how most documents reach Azure; the Indexer function's new episodes never pass a push site. Stateless (no watermark); the overlap is a free retry thanks to `modifiedAt`. Its writes go through the sync client, so a failed one is queued (see the failed-push retry row). |
| **Push mirror** (`EpisodeSearchIndexerService`) | The same episodes the Api/console push sends to Azure, upsert or delete, whatever Azure answered | Curator edits and removals show up in D1 at once, as in Azure. |
| **Failed-push retry** (`D1SearchPushRetryService`, Publisher, hourly after the drip) | Every D1 push the writer does not confirm (drip, push mirror, Api kind transfer and episode reparent) is queued as a `LookUps` item (`D1SearchPushRetry`, one per operation and document). Each hour the due items (up to 500) are re-sent, each decided from current Cosmos state: eligible → upsert, excluded or gone → delete. A confirmed send clears the item. | A failed write is no longer left out of search until the next drip. Backoff: each wait is a minimum of 5 min, doubling, capped at 6 h, and is applied at the next hourly run (retries run only in the hourly Publisher, so each wait rounds up to that run); abandoned after 10 sends (a minimum window of 22 h 35 min), logged once at Error, never retried. An abandoned item is cleared seven days after its last failure (the one that abandoned it), one bounded page of up to 500 per hourly run (#1711). The hourly log carries the pending, abandoned and stale counts; a Warning is logged only for stale pending pushes (first failure older than the window). Reconcile and rebuild are not queued: they have their own repair. |
| **Delete mirror** (`CatalogueD1Mirror.DeleteRemovedAsync`, Api, #1894) | Every Api route that removes documents from Azure search: `EpisodeSearchIndexCleanup.DeleteSearchEntry` / `DeleteSearchEntries` (episode hard `DELETE`, episode edit `removed=true` or reject, catalogue item exclusion and hard delete, news-organisation / news-show / TV-show removal cascade) and the podcast `removed=true` episode delete in `PodcastUpdateService`. The same ids are deleted from D1 whatever the Azure outcome | A hard delete leaves no `_ts` for the drip. Best-effort and idempotent: it never fails the request, a failure is logged at Warning with the stable prefix `D1 search sync failed deleting` and queued for retry by the sync client (#1709), and nothing is sent when the `d1Search` flags leave the writer inactive. Merge and move routes keep their own mirror (#1875, #1884, #1886). **Restore:** clearing a podcast's `removed` re-indexes its episodes at once (`IndexEpisodes`, batches of 100, which upserts the eligible ones to Azure and D1; best-effort). Restoring a news organisation, news show or TV show saves its children with `parentRemoved` cleared, which bumps `_ts`, so the Azure pull indexer and the hourly D1 drip re-add them within about an hour (not mirrored immediately). |
| **Not covered** | Cosmos **hard deletes** made outside the Api (data operations such as #1409 S1, direct Cosmos edits; no `_ts` left) | SP-2.2 reconcile (#1322) removes orphans. |

- **Same corpus as Azure:** documents come from the Azure push builders (`ToEpisodeSearchRecord`,
  `CataloguePlayableSearchDocument.For`), so image/service/identity rules are shared. Only the full
  description, `guests` and `modifiedAt` (= `_ts` × 1000) are added (SP-0.3). Eligibility
  (`D1SearchEligibility`) is Azure's: removed episode or podcast, denormalised `parentRemoved`, removed film.
- **Never breaks Azure:** the writer catches every D1, network and Auth0 failure, logs it at Error with the
  status and the Worker's message, and returns it. The Publisher guards the drip again. Azure results are
  returned unchanged.
- **One index:** the Functions write the **production** D1 index only (there are no preview Functions; Jon,
  17 Nov 2026). Settings: `d1Search:Enabled`, `d1Search:ClientId`, `d1Search:ClientSecret`, plus the existing `api:Endpoint`, `auth0client:Domain` and `auth0client:Audience`. With an `api://` `entra:Scope` (#1918) only `d1Search:Enabled` and `api:Endpoint` are needed.
- **Podcast ids (#1706):** `d1Search:SendPodcastIds` (bicep `d1SearchSendPodcastIds`, **false** by default) gates the
  `podcastSpotifyId` and `podcastYouTubeId` keys on episode documents, in the one writer that serialises every request
  (drip, reconcile, push mirror, episode move, rebuild load). The Worker rejects unknown keys with a 400, so switch it
  on only after Api migration `0007_podcast_ids.sql` is applied to production and the Worker from Api PR #384 is live.
  While it is off, the keys are never sent and existing rows stay NULL.
  - **Durable flip:** `param d1SearchSendPodcastIds = true` in `Infrastructure/functions.bicepparam` (next to
    `d1SearchProductionEnabled`), by a later PR. That is an `Infrastructure/**` change, so it runs a full provision (mind
    `PROVISION_LATCH`). A hand-set app setting `d1Search__SendPodcastIds=true` is only a stop-gap: `deploy.yml` re-applies
    the bicep default `false` on every provision and silently turns it off again.
  - **Order after the flag is on:** run `HydrateEpisodePodcastProjections` (dry-run, then apply), then an incremental
    reconcile. Run both only after the flag is on, or the re-sent documents carry no ids. A console run needs
    `d1Search:SendPodcastIds=true` in its own settings too: an upsert without the keys writes NULL over them.
  - **Rows the hydrate misses:** an episode saved after this code shipped but before the flag was on already has the ids
    in its projection, so the hydrate skips it, and a reconcile (`--full` too) does not re-send a row whose `modifiedAt`
    is unchanged. Its D1 row stays NULL until the episode is next saved, or until a rebuild load re-sends every
    document. Switch the flag on soon after the merge to keep this set small.
  - **Churn while off:** until episodes are hydrated, every episode of a changed podcast that has a Spotify or YouTube id
    is `IsBehind` and is re-sent as `ParentChanged`. With the flag off the wire body is identical, so this is D1 write
    churn with no effect; it stops once the episodes are hydrated or re-saved.
- **Switch:** `d1Search:Enabled` (bicep `d1SearchProductionEnabled`, **false** until Jon's OK). Enabled without
  endpoint or credentials is skipped with one warning. Other console apps have no D1 writer settings, so they never
  write D1. The one exception is `D1SearchReconcile` (SP-2.2): it reuses `api:Endpoint` and `auth0client:Domain` /
  `Audience`, reads `d1Search:ClientId` and `d1Search:ClientSecret` from local user secrets, and keeps non-secret
  defaults (the drift threshold) in its `appsettings.json`. It never reads Key Vault (only the Functions do, through
  bicep). It does not require `d1Search:Enabled` and stays dry unless `--write`.
- **Tokens:** with an `api://` `entra:Scope`, the managed-identity token cached by Azure.Identity (above).
  Otherwise one Auth0 client_credentials token, cached until five minutes before expiry (Auth0
  meters M2M tokens); a 401 drops it.

### Weekly reconcile

Indexer timer: Cosmos id inventory ↔ D1 ids → upsert missing/stale, delete orphans.
Define a **drift threshold**: small → patch; large / failed migration / tokenizer change
→ full rebuild (below).

#### As built (SP-2.2, #1322)

```mermaid
flowchart LR
  T["Indexer timer D1SearchReconcile<br/>Sun 04:30 UTC, 4.5 min budget"] --> R
  C["D1SearchReconcile console<br/>(backfill, full passes)"] --> R
  R["D1SearchReconciler (production index)"] -->|"GET /search/admin/docs/inventory<br/>(Api, keyset pages of 5000)"| INV["D1 {id, modifiedAt}"]
  R -->|"pass 1: ids only"| CAT["D1SearchCatalogue<br/>(Cosmos, same builders as the drip)"]
  R -->|"write requested and drift within threshold<br/>(or --allow-drift)"| P2["pass 2: upsert missing/stale (100/req)<br/>then delete orphans (1000/req)"]
```

| | |
|---|---|
| **Missing / stale / orphan** | Missing: eligible in Cosmos, not in D1. Stale: D1 `modifiedAt` older than Cosmos `_ts`. Orphan: in D1 but not eligible in Cosmos (removed, ineligible, hard-deleted, podcast gone). A playable whose document fails to build is neither written nor deleted. |
| **Drift** | (missing + stale + orphans) / max(D1 count, eligible count). Above `d1Search:Reconcile:DriftThreshold` (default **5%**), nothing is written (outcome `RefusedDrift`). Use a full rebuild (SP-2.3) or a deliberate `--allow-drift` backfill. |
| **Dry run by default** | The timer writes only when `d1Search:Reconcile:Write` is `true` (false by default; nothing in bicep sets it). The console writes only with `--write`. **Production D1 is written only with Jon's OK.** |
| **Initial backfill** | D1 is empty, so drift is 100%. Use `D1SearchReconcile --write --allow-drift` with Jon's OK (writer credentials from local user secrets; the drift threshold from the console's `appsettings.json`). It's too long for the Indexer's 5-minute `functionTimeout`, so it runs from the console. Re-running is safe (idempotent; `modifiedAt` guard). |
| **Two scans at most** | Cosmos is scanned once to plan (`id → modifiedAt` of eligible playables) and diffed against the D1 inventory. A second scan happens only when writing, and it sends just the planned documents. |
| **Memory** | The eligible map and the inventory (about 90k ids each) and id sets only. Documents are streamed, never all held. |
| **Failure** | An unreadable inventory fails the run (a partial one would make live documents orphans). A failed write stops the run and reports `Failed`. With the sync off the outcome is `NotConfigured` and nothing is read. The timer never throws. |

### Rebuild (SP-2.3, #226): shadow tables and a rename swap

On demand, not scheduled: for drift above the reconcile threshold, corruption or a tokenizer change, a few times a
year (Jon, 20 Nov 2026). Jon runs it from the console: `D1SearchReconcile --rebuild --write`. The Api side is
`/search/admin/rebuild` (Api #290; see `workers/search/README.md`).

```mermaid
flowchart TD
  S["status: abort a leftover loading / swappedBack rebuild,<br/>resume a leftover swapped one"] --> ST["start: empty search_docs_new,<br/>search_doc_subjects_new, search_fts_new + triggers"]
  ST --> L["load: whole catalogue from Cosmos, 100 per request,<br/>each id once, counted per kind<br/>(push, drip and reconcile write to both meanwhile)"]
  L -->|"any eligible playable failed to build"| AB["abort: drop shadow<br/>(live untouched)"]
  L --> SW["swap: Worker verifies counts ± tolerance, FTS rows,<br/>no shrink beyond d1Search:Rebuild:MaxShrink, FTS structure;<br/>then one db.batch() renames live → _old, _new → live"]
  SW -->|"409 VerificationFailed"| AB
  SW --> CK["check: FTS integrity against the new table,<br/>sample searches must hit,<br/>full reconcile --write within the drift threshold"]
  CK -->|"all pass"| FIN["finish: drop _old"]
  CK -->|"any fail"| BACK["swap-back: _old → live (it kept receiving writes), then abort (drop the new tables)"]
```

| | |
|---|---|
| **Same database** | Shadow tables live next to the live ones; the swap is `ALTER TABLE … RENAME` in one `db.batch()`, so readers see wholly old or wholly new. Triggers and secondary indexes are dropped and recreated from the live SQL, because a rename does not rewrite the FTS `content=` option or the FTS special column inside triggers. |
| **Writes during the load** | While a rebuild is `loading`, `POST /search/admin/docs` writes to the live and the shadow tables. A delete that races the console's Cosmos read can bring a document back into the shadow; the post-swap reconcile removes it. A drip batch sent during the swap's transaction gets a 503 and is retried. |
| **Writes after the swap** | Until finish or swap-back, the Worker writes every push to the parked `_old` tables too (they get their own triggers at the swap). A swap-back therefore restores an index that missed nothing written during the checks, including the post-swap reconcile, and needs no catch-up. |
| **Checks straight after the swap** | Jon: "can we run checks and drop sooner?" The console runs the checks itself and drops the old tables as soon as they pass, so there is no hour of parked tables. Any failure swaps the old index straight back and drops the new one. |
| **Config** | In the console's `appsettings.json`: `d1Search:Rebuild:Tolerance` (default 50: documents the drip and push may add or remove during the load), `d1Search:Rebuild:MaxShrink` (default 0.5) and `d1Search:Rebuild:SampleQueries` (at most 10; default `cult`, `scientology`, `podcast`). `MaxShrink` is deliberately separate from `d1Search:Reconcile:DriftThreshold`: a rebuild is the fix for a drifted (often bloated) live index, so the new one may rightly be much smaller. The Cosmos counts are the real size gate. The drift threshold still gates the post-swap reconcile. |
| **Interrupted runs** | Run `--rebuild --write` again. A rebuild left `loading` or `swappedBack` is aborted (the live index was never changed) and a new one starts. One left `swapped` (new index live, not yet checked) is checked and settled without loading again. A swap, finish or swap-back whose answer is lost is confirmed by reading the state. If the state reads `none` after a failed finish, the old tables were dropped and nothing more is needed; a rerun from `none` starts a new rebuild. |
| **Swap timing** | The swap rebuilds five secondary indexes over the whole new generation in its batch (D1 30 s per statement). Prove it on a production-sized preview index before the first production rebuild. |
| **Exit code** | 0 only for `Rebuilt`. `Refused` (nothing swapped), `SwappedBack`, `Failed` and `NotConfigured` exit 1, with the problems on standard error. |

**Not adopted: dual database** (`SEARCH_DB_A` / `SEARCH_DB_B` + KV active pointer). Revisit only if
rebuild-while-serving interferes with live reads.

## Durable Objects?

**No — start without one** (epic §5A).

| Need | Why not a DO |
|------|----------------|
| Multi-writer race | D1 serializes writes on the primary |
| Ordering / retries | Idempotent upserts + `modified_at` |
| Burst during reconcile | Prefer **Cloudflare Queues** + `db.batch()` consumer |
| Weekly swap pointer | Rename batch is already atomic; KV pointer eventual consistency is fine |

A DO would put a single-object hop on a read-heavy path for fencing guarantees search
does not need (seconds of staleness are acceptable).

## Read replication (global)

Demo DB (2026-11-08): `running_in_region: WEUR`, `read_replication.mode: disabled`,
`jurisdiction: null`.

Enable `read_replication.mode: auto`:

- Cloudflare places a **read replica in every supported region**: ENAM, WNAM, WEUR, EEUR,
  APAC, OC (including the primary’s region).
- **No extra storage/compute charge** — same `rows_read` / `rows_written` billing.
- Writes always hit the **primary** (keep WEUR near Azure Functions / Cosmos).
- Reads must use the **Sessions API** (`env.DB.withSession(...)`); without it replicas
  exist but every query still hits the primary.
- Replica lag is async; session bookmarks give sequential consistency.
- If a jurisdiction were set, replicas would be pinned inside it — we have none.

Serves the browse path (~93.7% of traffic) from nearby replicas. Drip writes and rename
swaps propagate automatically.

## Autosuggest (unaffected)

`SearchSuggestionsIndexBuilder` → `PublishR2` → R2 → Api `searchSuggestions` (edge-cached)
never touches Azure Search. Post-cutover enrichment from D1 vocabulary is SP-5.3, not a
blocker for swap.
