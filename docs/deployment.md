# Deployment guardrails

**Read this before changing anything under `scripts/` or deploying function apps.**

## Source of truth

Production deploys are defined by:

| Artifact | Role |
|----------|------|
| [`.github/workflows/deploy.yml`](../.github/workflows/deploy.yml) | Build, test, provision (bicep), deploy all three function apps |
| [`Infrastructure/function.bicep`](../Infrastructure/function.bicep) | Flex Consumption hosting, blob-container deployment target, app settings |
| [`Infrastructure/functions.bicep`](../Infrastructure/functions.bicep) | Per-app settings and module wiring |
| [`global.json`](../global.json) | Pins **stable .NET SDK 11.0.x** for local CLI (`rollForward: latestFeature`). Never publish Functions with a preview SDK. |

**CI does not use local PowerShell scripts.** Agents must not replace or extend the CI mechanism without explicit user approval.

Local `scripts/deploy-function-local.ps1` (used by `deploy-api.ps1` / `deploy-discover.ps1` / `deploy-indexer.ps1`) **refuses** to publish if `dotnet --version` is not stable `11.x` (preview/RC or other majors fail fast).

## CI vs local (1:1)

| Step | CI (`deploy.yml`) | Local (`deploy-*.ps1` → `deploy-function-local.ps1`) |
|------|-------------------|-------------------------------------|
| Publish | `dotnet build -m:1` then `dotnet publish --no-build` (`-c Release -r linux-x64`, `SkipEnsureDependencyInjectionBuilt`) — avoids MSB4018 deps.json races on shared Class-Libraries | Same (`-c Release -r linux-x64` → `scripts/.deploy-local/<name>`; optional `-SingleNodeMsBuild`) |
| Package | Folder artifact (Linux paths; `include-hidden-files: true` for `.azurefunctions/`) | `New-LinuxFunctionAppZip` — forward-slash zip (Windows and Linux) |
| Deploy | `Azure/functions-action@v1` → `package: output/<name>` → `api-infra` / `discover-infra` / `indexer-infra` | Upload `released-package.zip` to bicep deployment container → `az functionapp restart` |
| App settings | Bicep only | **Never changed** by deploy scripts |
| Provision | Bicep when `Infrastructure/**` changes **or** manual `workflow_dispatch` with `run_provision=true`; Cosmos/functions before subscription budget; `*-deploy` requires `needs.provision.result == 'success'` **and** `needs.provision.outputs.deploy_allowed == 'true'` (latch + same-run gate; no package deploy on provision failure) | Not run locally — and local package upload **does not** honour `PROVISION_LATCH` (see § Provision latch) |

**Manual run:** Actions → **Provision and Deploy** → **Run workflow** → branch `main`. Set **run_provision** to create/update Cosmos containers and function app settings even when this commit did not touch `Infrastructure/**` (e.g. retry after a failed provision). Leave it off to redeploy packages only. Provision failure still blocks `*-deploy`. A dispatch from any other branch does not provision or deploy.

**Storage account kind:** [`function-storage.bicep`](../Infrastructure/function-storage.bicep) takes `storageKind`. The workflow passes `Storage` for `cultpodcastsstg`. The module also forces kind `Storage` when the account name is `cultpodcastsstg`, so a provision does not upgrade that account to `StorageV2`. The upgrade is one-way and is a separate change. Azure rejects kind `Storage` on a new account (`AccountKindNotSupported`).

### PR gate (required check for `main`, #1374)

Every pull request into `main` runs **PR gate** (`.github/workflows/pr-gate.yml`). Its final job **`gate`** is the one check branch protection requires (shown as `PR gate / gate`). It is red when any of these fail:

| Job | What it checks |
|-----|----------------|
| `build` | The **Build** workflow (`dotnet.yml`, called via `workflow_call`): restore, slnx/slnf asserts, build, all tests, coverage gate (unless merge-tip `skip_coverage`), unit-test guardrails, Pester |
| `actionlint` | Pinned actionlint over `.github/workflows/**` (shellcheck/pyflakes off). Catches invalid workflows such as the unknown `permissions: variables: write` scope from #1309, which GitHub rejected before any job ran |
| `bicep` | Pinned Bicep CLI `bicep build` of every `Infrastructure/**/*.bicep` (no Azure login). `functions.bicepparam` is not built: it reads deploy-time environment variables |

PRs into other branches still run **Build** directly. **Provision and Deploy** is never part of the gate.

**PRs with no C# change (#1958).** The same `detect` job also lists the PR's files (`pulls.listFiles`, paginated, fails closed at 3000 or on any API error). When **every** file (both ends of a rename) is on a positive allowlist, `skip_heavy=true` and `build` is skipped for any tip shape, with `gate` still running and reporting. This is an always-run job pattern, not workflow-level `paths:` filters, so the required checks `gate` and `review-gate` are always reported (a path-filtered required workflow would stay pending and block merge). Allowlist (`isPrNonBuildPath`): `docs/**` (not `docs/contracts/**` or `docs/episode-language.md`, which tests read), `*.md`, `.cursor/**`, `.github/scripts/**`, `.github/ISSUE_TEMPLATE/**`, `Infrastructure/**` (not `functions.bicep`, `cosmos-db.bicep`, `function-application-insights.bicep` or `log-analytics-workspace-transforms.bicep`, which C# tests read; the `bicep` job always compiles them) and `.github/workflows/*.yml` other than `dotnet.yml` and `pr-gate.yml` (`actionlint` always runs). Everything else runs the full build: `*.cs`, `*.csproj`, `*.slnx`, `Directory.*`, `global.json`, NuGet config, `*.json`, `scripts/**` (Pester and guardrail inputs), `contracts/**`, `plans/**` and any unknown path. A drift test in `pr-gate-detect.test.cjs` scans the C# test sources for reads under `Infrastructure`, `docs`, `.cursor` and `.github` (and root markdown) and fails if one is skippable. The `scripts` job of PR gate runs these node tests on every PR, so `gate` is red when they fail. Merge-from-main behaviour below is unchanged, except that the `docs/episode-language.md` deny also applies to merged-in main files (safer). Merging `Infrastructure/**` still triggers Provision and Deploy on `main`; that workflow is untouched.

**Merge-from-main tips (#1555).** An early `detect` job (`.github/scripts/pr-gate-detect.cjs`) sets `skip_heavy=true`, and then the whole `build` job is skipped, only when **all** of these hold:

1. The PR tip is a chain of pure merge-from-base commits (two parents, second parent on `main`, merge delta a subset of the `main` side, tip matches `main` on every main-touched path, at most 10 hops; `.github/scripts/merge-only-tip.cjs`). Filename overlap with `main` is allowed when those checks hold (stacked / cherry-pick tips). The compare API lists at most 300 files in a single page, so any listing that reaches 300 is treated as truncated and fails closed.
2. Walking first parents reaches a commit whose `gate` check-run (GitHub Actions app) concluded `success`. That run built and tested the PR's own code.
3. Every file the merged-in `main` side touched is on a **non-build allowlist**: `docs/**` (not `docs/contracts/**`), any `*.md`, `.cursor/**`, `.github/scripts/**` and `.github/ISSUE_TEMPLATE/**`. A clean absorption of `main` does not imply the combination compiles: `main` can rename an API in one file while the PR calls it from another. `main`'s own CI covers `main`'s content on its own, **not** PR plus `main` together, so any merged-in change to code, projects, workflows, scripts or contracts still runs restore/build/test.

When (1) and (2) hold but (3) does not (merge-from-main tip absorbed build-affecting `main` files), `detect` sets `skip_coverage=true`: the Build job still runs restore/build/test for the PR+`main` combo, but skips the episode-domain coverage gate (~2 min of a second instrumented pass). The prior green `gate` already covered the PR's own tip. `skip_coverage` is only ever `true` together with `skip_heavy=false`: when the whole build is skipped there is no coverage pass to skip, so it reads `false`. Feature commits, rebases and non-merge tips always run coverage.

Coverage is also kept when the merged-in `main` side changed the coverage machinery itself: `scripts/coverage-gate.ps1`, `plans/episode-domain-refactor/coverage-baseline.json` or `.github/workflows/dotnet.yml`. The prior green gate judged the PR against the old script and baselines, so the tip must be judged against the new ones (`COVERAGE_MACHINERY_PATTERNS` in `pr-gate-detect.cjs`). The `Build` workflow only skips the coverage step when its `skip_coverage` input is exactly boolean `true` (default `false`), so `push` and `pull_request` runs on other bases, and a failed `detect`, always run coverage; `pr-gate-detect.test.cjs` guards that wiring.

No NuGet cache is configured on `setup-dotnet`: `dotnet.yml` never runs on `main`, so no cache entry exists for a new PR to read (PR caches are scoped to `refs/pull/<n>/merge`), and each PR would write its own ~1 GB entry against the repository quota for a restore that measures about 36 s cold.

`actionlint` and `bicep` still run on every tip. The `gate` job accepts a skipped `build` only when `detect` succeeded with `skip_heavy=true`; that verdict lives in `.github/scripts/pr-gate-verdict.cjs` and is unit tested (a failed `detect` still runs the full `build`, a missing required job fails the gate). Rebases, feature commits, evil or divergent merges, a red, cancelled or missing prior gate and any API error run the full build with coverage (`github.event.before` is not used: it is unreliable on `pull_request`).

**Trust.** `PR gate` runs on `pull_request`, so `detect`, `merge-only-tip.cjs`, `pr-gate-verdict.cjs` and `pr-gate.yml` come from the PR's own merge ref: the skip decision runs PR-supplied code. It is only as strong as the existing "`gate` is required on `main`" model, where a PR author already controls the rest of the gate. Unlike `review-gate`, it does not run `main`'s copy.

Branch protection for `main` (set by Jon, after the gate has one green PR run): require status checks → `gate`, and require branches to be up to date before merging.

### Review gate (`review-gate` status, #1507)

**Review gate** (`.github/workflows/review-gate.yml`, job `publish-status`) is not part of PR gate and does not look at CI. It publishes a commit status `review-gate` on the PR head SHA. That status is green when the PR has the label `review-acceptable` **and** a trusted reviewer has posted a **visible** verdict for the current head: a PR comment or review whose rendered body says `Acceptable to merge on head <full sha>` with substantive review text. A hidden `<!-- review-gate: acceptable ... -->` marker or an Approve with no such text never turns it green (its description says what is missing). A trusted **Changes requested** review, visible text or marker for the head fails it. A new push removes the label and turns it red, **except** a head that is only merge-from-base commits on top of a SHA with a visible acceptable verdict: the acceptance and label carry across it with no re-mark (#1555; `.github/scripts/merge-only-tip.cjs`, same checks as above, first-parent walk to the nearest trusted verdict, changes-requested blocks, API errors fail the status but keep the label). When the status is failure the Actions job also fails so the check run matches. CI must be green separately. It is a process interlock, not a security boundary: every agent posts as the same OWNER account. The reviewer's steps are in `AGENTS.md` § Review gate. Once it is merged, branch protection on `main` should require both `gate` and `review-gate`, with `review-gate`'s source pinned to GitHub Actions (that change needs Jon's OK).

### Provision latch (`PROVISION_LATCH`) — HARD for agents

**Why:** If a `run_provision` attempt fails (e.g. #1295 budget before Cosmos/settings), later merges with **no** `Infrastructure/**` change still used to ship packages from `main` (including the dependent code) while bicep never applied — host crash / missing containers. The latch stops that.

| Event | Effect |
|-------|--------|
| `run_provision=true` and provision **fails** | Sets repo Actions variable `PROVISION_LATCH` to `blocked\|<sha>\|<run_id>\|<run_url>` |
| `run_provision=true` and provision **succeeds** | **Deletes** `PROVISION_LATCH`; sets job output `deploy_allowed=true` for this run |
| Package-only run (`run_provision` false) while latch is set | **Blocks** `*-deploy` (provision job fails on the latch step; `deploy_allowed=false`) |
| Latch unset | Package-only deploys allowed as before |

**Same-run gate (`deploy_allowed`) vs cross-run latch (`vars.PROVISION_LATCH`):** `*-deploy` jobs must use `needs.provision.outputs.deploy_allowed == 'true'`, **not** a re-read of `vars.PROVISION_LATCH`. After a successful clear in the same workflow, the `vars` context can still be stale; the job output is the authoritative same-run signal. Keep `PROVISION_LATCH` as the **cross-run** latch only (blocks later package-only runs until provision succeeds). Do not “simplify” `*-deploy` back to `vars.PROVISION_LATCH` — that re-breaks post-clear deploys.

**Clear the latch (preferred):** Actions → Run workflow → `run_provision=true` → succeed end-to-end (Cosmos → functions → budget).

**Bypass (break-glass only — does not clear the latch):**

1. Actions → Run workflow → enable **`bypass_provision_latch`** (allows `*-deploy` **this run only**; next package-only run is still blocked until provision succeeds or the variable is deleted).
2. Or delete the variable: `gh variable delete PROVISION_LATCH --repo cultpodcasts/RedditPodcastPoster`

**Token for set/clear:** repo Actions secret **`RPP_VARIABLES_TOKEN`** — classic PAT with access to this repo that can manage Actions variables, or a fine-grained token with **Variables: Read and write** on `cultpodcasts/RedditPodcastPoster`. `GITHUB_TOKEN` cannot use a `variables: write` permission (invalid scope; broke all deploys after #1309 — see #1373). Without `RPP_VARIABLES_TOKEN`, the latch step still gates `deploy_allowed` for the current run but cannot persist/clear `PROVISION_LATCH` across runs.

**Agents (HARD):**

- Never set `bypass_provision_latch` or delete `PROVISION_LATCH` unless the user **explicitly** asks for that break-glass in the **current** conversation.
- Prefer fixing / re-running provision (`run_provision=true`) over bypass.
- Do not treat a green package-only deploy as “infra is healthy” while the latch is set.
- Never use local `scripts/deploy-*.ps1` or **deploy functions & clis** as a workaround for a latch-blocked / failed Actions package-only run unless the user explicitly asks for that break-glass **and** acknowledges infra may be incomplete (unapplied bicep). Local scripts do not read `PROVISION_LATCH` and can recreate the #1295→#1299 incident.
- Authoritative: this section + [production-deploy-truth.mdc](../.cursor/rules/production-deploy-truth.mdc).

**Budget start date:** Azure rejects updates that change a Consumption budget’s `timePeriod.startDate`. `functions-budget-subscription.bicep` keeps a fixed `budgetStartDate` (must match the live `functions-cost-budget-infra` create date). Do not use `utcNow()` — that failed provision on #1295 and skipped Cosmos before FileKeyClaims could be created.

Target apps (resource group `AutomatedInfra`):

| Function | App name | Blob container (bicep) | Blob name (bicep) |
|----------|----------|------------------------|-------------------|
| api | `api-infra` | `api-deployment` | `released-package.zip` |
| discover | `discover-infra` | `discovery-deployment` | `released-package.zip` |
| indexer | `indexer-infra` | `indexer-deployment` | `released-package.zip` |

Bicep configures Flex Consumption (`FC1`) with `functionAppConfig.deployment.storage.type: blobContainer` pointing at `cultpodcastsstg/<container>`. CI's `functions-action` uploads and activates on Linux; local Windows mirrors the same outcome via blob upload + restart.

## Production path (normal)

Merge to `main` → **Provision and Deploy** (`deploy.yml`) auto-deploys `api-infra`, `discover-infra`, and `indexer-infra`. Agents must not run local Function deploy scripts merely because a PR merged. Prove the release with a successful `deploy.yml` run (see [production-deploy-truth.mdc](../.cursor/rules/production-deploy-truth.mdc)).

## Fallback — local single commands

Use only when Actions is unavailable, or the user explicitly asks for script deploy / **deploy functions & clis**. Local scripts **do not** honour `PROVISION_LATCH` — do **not** use them to work around a latch-blocked Actions run unless the user explicitly asks for that break-glass **and** acknowledges infra may be incomplete. Prefer `run_provision=true` (see § Provision latch).

```powershell
az login
.\scripts\deploy-api.ps1
.\scripts\deploy-discover.ps1
.\scripts\deploy-indexer.ps1
```

Each wrapper resolves Azure target details (resource group, app name, storage account, deployment container) then forwards to `deploy-function-local.ps1` with the matching `-FunctionName`. Other parameters (`-SkipPackaging`, `-NoRestore`, `-DeploymentMode`, etc.) pass through unchanged.

Publish uses parallel MSBuild by default (normal `dotnet publish` speed) and retries up to 3 times on failure, which covers occasional CS2012 / MSB4018 (`GenerateDepsFile` deps.json) locks on shared `Class-Libraries/*/bin|obj/Release` from the ProjectReference graph. Pass `-SingleNodeMsBuild` on `deploy-function-local.ps1` if locks persist. Actions CI avoids the race with single-node `dotnet build` then `publish --no-build` (see table above).

### Saved JSON config (per app)

| Wrapper | Config file (gitignored) |
|---------|--------------------------|
| `deploy-api.ps1` | `scripts/deploy-api.json` |
| `deploy-discover.ps1` | `scripts/deploy-discover.json` |
| `deploy-indexer.ps1` | `scripts/deploy-indexer.json` |

Each JSON file stores `resourceGroup`, `appName`, `storageAccount`, and `container`. On run:

1. If the JSON exists, the script shows saved values and prompts `Use these details? (Y/n)`.
2. If you accept (or pass all four `-ResourceGroup`, `-AppName`, `-StorageAccount`, `-DeploymentContainer` on the command line), those values are used.
3. Otherwise, interactive `az` prompts list resource groups, apps, storage accounts, and blob containers; choices are saved back to the JSON for the next run.

Preview without deploying: add `-WhatIf`.

When not using saved JSON or explicit parameters, `deploy-function-local.ps1` still applies its own fallbacks (RG `AutomatedInfra`, app `*-infra`, storage `cultpodcastsstg`, bicep deployment container, blob `released-package.zip`).

## Windows zip packaging (required locally)

`Compress-Archive` produces backslash paths in the zip. Linux Flex hosts cannot load `.azurefunctions/` from such packages — this broke `discover-infra` in June 2026.

**Allowed fix:** `New-LinuxFunctionAppZip` in `AzureWebAppDeploy.ps1` — forward-slash paths only, validates `.azurefunctions/` at zip root. This is a **packaging** fix for Windows and Linux, not a new deployment mechanism. Linux must trim `/` as well as `\` or zip entries become `/.azurefunctions/...`.

**Do not** revert to `Compress-Archive` for function app packages.

## Flex Consumption activation

After uploading to the bicep deployment container, restart the function app:

```powershell
az functionapp restart -g AutomatedInfra -n discover-infra
```

This is what `deploy-function-local.ps1` does in `FlexBlob` mode (default). Proven when OneDeploy paths fail from Windows (`az webapp deploy` / `az functionapp deploy --src-path` can return 502 on these Flex hosts).

Provision of [`functions.bicep`](../Infrastructure/functions.bicep) creates every queue-trigger queue on the `AzureWebJobsStorage` account (#1854); a package-only deploy does not. The scale controller queries each trigger queue on every host start, so an undeclared queue logs `Error querying for queue scale status` until its first enqueue:

| Queue | `-poison` queue | Constant |
| --- | --- | --- |
| `discovery-submission-apply` | `discovery-submission-apply-poison` (also a trigger) | `DiscoverySubmissionApplyQueueMessage` |
| `podcast-backlog-confirm` | `podcast-backlog-confirm-poison` | `PodcastBacklogConfirmQueueMessage.QueueName` |
| `podcast-kind-transfer` | `podcast-kind-transfer-poison` | `PodcastKindTransferQueueMessage.QueueName` |

Provisioning (Actions `run_provision=true`) is the owner's call. Creating the missing queue manually in the storage account would stop the warning immediately (also the owner's call). A FunctionHost.Tests rule (`QueueTriggerDeclarationRules`) fails when a `[QueueTrigger]` queue is not declared in `functions.bicep`.

### Do not change app settings

Local deploy scripts are **code-only**. App settings come from bicep ([`Infrastructure/functions.bicep`](../Infrastructure/functions.bicep)). Never add `az functionapp config appsettings set` to deploy scripts unless the user explicitly requests it.

### Provision before code (required Cosmos settings)

`CosmosDbSettingsValidator` fails host start (`OptionsValidationException` / exit 134) when any required `cosmosdb__*` container key is missing. Code deploys (Actions or local scripts) **never** apply app settings. When `CosmosDbSettings` / `functions.bicep` gain new required keys, provision **before** shipping code:

1. Apply Cosmos containers (`Infrastructure/cosmos-db.bicep`) when new containers are approved.
2. Apply / re-provision `Infrastructure/functions.bicep` (or manually set the keys on `indexer-infra`, `discover-infra`, and `api-infra`) so app settings match the validator.
3. Only then merge to `main` (Actions deploy) — or, as fallback, run `deploy-indexer.ps1` / `deploy-discover.ps1` / `deploy-api.ps1`.

**Catalogue content types (Phase 1) — five new required keys** (also in `functions.bicep` `cosmosdb` object):

| App setting | Container |
|-------------|-----------|
| `cosmosdb__TvShowsContainer` | `TvShows` |
| `cosmosdb__TvShowEpisodesContainer` | `TvShowEpisodes` |
| `cosmosdb__FilmsContainer` | `Films` |
| `cosmosdb__NewsOrganisationsContainer` | `NewsOrganisations` |
| `cosmosdb__NewsShowsContainer` | `NewsShows` (#1616 slice 1; container must be provisioned before code that validates it is live) |
| `cosmosdb__NewsReportsContainer` | `NewsReports` |
| `cosmosdb__FileKeyClaimsContainer` | `FileKeyClaims` |
| `cosmosdb__EpisodeLookupMissesContainer` | `EpisodeLookupMisses` (Index miss memory #1558) |
| `cosmosdb__ParentKindTransferJobsContainer` | `ParentKindTransferJobs` (kind-transfer job status #1665, Cosmos ttl 7 days) |

| `cosmosdb__IndexPreviewHandoffsContainer` | `IndexPreviewHandoffs` (ephemeral preview hand-off #1656, Cosmos ttl 10 min) |
| `cosmosdb__BacklogConfirmJobsContainer` | `BacklogConfirmJobs` (backlog-confirm job status #1668, Cosmos ttl 7 days; defaults to this name) |
| `cosmosdb__DiscoveryIdentityHoldsContainer` | `DiscoveryIdentityHolds` (discovery identity holds #1703, per-item Cosmos ttl: open 30 days / finished 7 days; defaults to this name). **Excluded** from CosmosDbDownloader backups, `cultpodcasts-ds`, DatabasePublisher, PublishR2 and search. Provision the container (`cosmos-db.bicep`) before the Api that records holds is deployed, because a missing container makes recording a hold fail. |
| `cosmosdb__StagedSubmissionsContainer` | `StagedSubmissions` (staged submits #1211 / #1679; per-item Cosmos ttl, pending 14 days / finished 7 days). **Excluded** from `cultpodcasts-ds`, DatabasePublisher and PublishR2; **included** in CosmosDbDownloader backups. |
| `cosmosdb__StagedSubmissionClaimsContainer` | `StagedSubmissionClaims` (atomic per-URL staging claims #1698; short per-item ttl lease, claim id = hash of the normalised URL). **Excluded** from `cultpodcasts-ds`, DatabasePublisher, PublishR2 and CosmosDbDownloader backups (leases only, nothing to restore). Created by `cosmos-db.bicep`; defaults to `StagedSubmissionClaims`, so Function apps start before the setting is applied, but provision the container before the staging flag is turned on, because a missing container makes every stage fail. Local dev: add `"cosmosdb:StagedSubmissionClaimsContainer": "StagedSubmissionClaims"` to the .NET `secrets.json`. |

Shipping Phase 1 code (or later keys such as `FileKeyClaims` / `EpisodeLookupMisses` / `ParentKindTransferJobs` / `IndexPreviewHandoffs` / `StagedSubmissions`) without those settings on every Function app is the same class of miss as the TitleCasingRules incident. The container must exist in Cosmos (`cosmos-db.bicep`) before code that validates the matching `cosmosdb__*Container` key is live. (`StagedSubmissionsContainer` defaults to `StagedSubmissions` in S1, so Function apps still start if this setting is not yet applied; provision this container before the staging flag is turned on.)

### Submit staging rollout (#1687)

Feature entry doc: [`staged-submissions.md`](staged-submissions.md). The flag is a normal app setting in [`functions.bicep`](../Infrastructure/functions.bicep); agents never set it by hand.

| App setting | Default | Notes |
|-------------|---------|-------|
| `submitStaging__Enabled` | `true` in `functions.bicep` from the flip PR (#1954); code default off | Gates staging in discovery curation and the staged read and supervisor routes. Commit and discard of a pending item do not depend on it (#1844). Read by the **Api host** (`api-infra`) only: Discover and Indexer do not register `UrlSubmission`. |
| `submitStaging__UrlAttachBudgetSeconds` | `120` | Optional. Time budget for attaching the extra stored URLs of one commit (#1686). Leave unset. |
| `submitStaging__BulkApproveBudgetSeconds` | `150` | Optional. Wall-clock budget of one supervisor bulk approve (#1802). Leave unset. |

**Rollout order** (Jon runs every deploy; an agent never deploys, provisions or flips):

1. `StagedSubmissions` and `StagedSubmissionClaims` exist in the production Cosmos database (`cosmos-db.bicep`), and `cosmosdb__StagedSubmissionsContainer` / `cosmosdb__StagedSubmissionClaimsContainer` are on `api-infra`. A missing claims container makes every stage fail.
2. RPP code deployed with the flag still off (containers present; read and supervisor routes answer 404; commit and discard of a pending item work). The website submit path needs RPP #1813 first (merged).
3. Api Worker deployed (Api#351 routes, Api#352 passthrough; merged). The Worker is flag-agnostic: Azure answers 404 while off.
4. Website deployed (#756, #757; merged). The UI is unchanged until a `staged` outcome arrives.
5. Merge the flip PR (#1954, `submitStaging__Enabled: 'true'` in `functions.bicep`). **The merge is the flip:** a push to `main` that touches `Infrastructure/**` runs provision in **Provision and Deploy**, with no second step. The same provision creates the `Staged submission errors` alert (errors on the staged paths, emailed to the alerts action group).
6. Smoke test (Jon runs it; checklist on #1211 and in [staged-submissions.md](staged-submissions.md#smoke-test)), results recorded on #1211.

Preconditions to tick before step 5: `supervise` exists in the production Auth0 tenant and is assigned (no Auth0 apply by agents); the next CosmosDbDownloader backup includes `StagedSubmissions` and excludes the claims container; the follow-ups #1803 and #1805 are closed.

**Rollback.** Put `submitStaging__Enabled: 'false'` (or remove the block) in `functions.bicep` and provision. Do not edit the portal setting by hand: `app-settings.bicep` writes `union(currentAppSettings, appSettings)`, so a later provision restores whatever bicep names. Staged documents are not deleted
and expire by ttl (pending 14 days), but while the flag is off the staged read and supervisor routes answer 404 (the committer's approve and return return `Disabled`): pending items can still be committed and discarded (#1844) but not read, approved or returned; re-enabling the flag within the ttl restores reads and supervisor actions.
Do not use `bypass_provision_latch`, `PROVISION_LATCH` changes or the local deploy scripts for any of this (see [Provision latch](#provision-latch-provision_latch--hard-for-agents)).

### Episode JSON cutover (Phase 1 dual-key queries)

Phase 1 renames several Episode denorm wire names and adds `releaseSort`. **Deserialize bridges are not query-safe** — Cosmos SQL/LINQ evaluates stored JSON, not client setters. See epic § [Episode JSON cutover](./catalogue-content-types-epic.md#episode-json-cutover-phase-1).

**History:** Phase 1 shipped **dual-key** predicates and deserialize bridges so legacy docs kept matching; GATE 1 then ran the corpus wire rewrite (retired `films-refactor/EpisodeWireRewrite` tooling, removed in #1406). GATE 5 step 5 **dropped the bridges and dual-key** — code now reads and queries the new names only (`Playable.CosmosParentNotRemovedSql` = `parentRemoved` only, absent/null/false = not removed; `EpisodeCosmosFilters` / `PlayableCosmosFilters` filter on `releaseSort` only; search SQL projects `releaseSort as release` and `publisherSearchTerms` only).

**Before deploying code without the bridges:**

1. Confirm the Episodes container has **no** legacy wire names and every Episode has `releaseSort` — read-only audit (Cosmos Data Explorer, expect `0`):
   `SELECT VALUE COUNT(1) FROM c WHERE IS_DEFINED(c.podcastSearchTerms) OR IS_DEFINED(c.podcastLanguage) OR IS_DEFINED(c.podcastMetadataVersion) OR IS_DEFINED(c.podcastRemoved) OR NOT IS_DEFINED(c.releaseSort) OR IS_NULL(c.releaseSort)`
   **Do not add a `c.type='Episode'` filter.** The Episodes container holds only Episode docs, but their stored `type` may be the string `"Episode"`, the number `2`, or absent (GATE 1 rewrite accepted all three). On 30 Oct 2026 only 2,902 of 93,939 docs had `type='Episode'`, so a type filter checks about 3% of the corpus and can return `0` while legacy docs remain.
   If non-zero, investigate before deploying — the wire-rewrite console was retired after GATE 1.
   The `release` fallback was also dropped for TV show episodes and news reports (`PlayableCosmosFilters`, homepage, social posts, sibling search SQL), so run the same read-only check on the TV-show-episode and news-report containers (expect `0` each):
   `SELECT VALUE COUNT(1) FROM c WHERE NOT IS_DEFINED(c.releaseSort) OR IS_NULL(c.releaseSort)`
   A non-zero count there means those items drop out of "released since" filters and get a null search `release`; re-save them (e.g. via the admin edit, which writes `releaseSort`) before deploying.
2. Merge to `main`: the GitHub Actions **Provision and Deploy** workflow ([`deploy.yml`](../.github/workflows/deploy.yml), on push to `main`) auto-deploys the `api`, `discover` and `indexer` Function apps. The local `deploy-indexer.ps1` → `deploy-discover.ps1` → `deploy-api.ps1` chain is a **fallback only** (when Actions is unavailable). Then republish consoles that use these libraries (e.g. CreateSearchIndex, FindDuplicateEpisodes) before their next run.
3. **Removed parents never reach search.** The episode datasource SQL (`CreateSearchIndexProcessor.ActiveEpisodesFilter`) excludes `parentRemoved` **and** keeps a guard on the retired `podcastRemoved` key (GATE 1 rollback historically wrote `podcastRemoved: true` back); `RemovedParentExclusionRules` pins both, plus the TV/news sibling `parentRemoved` exclusion. Do not drop either arm.
   **The deployed datasource SQL must match the code.** Azure Search keeps the query it was given when its datasource was last written. Deploying the apps does not change it. The live episode datasource (`cultpodcasts-ds`) must match `CreateSearchIndexProcessor.EpisodeDataSourceQuery()`, and the TV-show-episode and news-report sibling datasources must match `PlayableSearchSql`. **Whenever a change to `ActiveEpisodesFilter` (or the sibling WHERE clause) merges, updating the datasource is required, not optional:**
   ```powershell
   CreateSearchIndex --update-existing --index cultpodcasts --datasource cultpodcasts-ds                 # episode datasource only (ActiveEpisodesFilter changed)
   CreateSearchIndex --update-existing --index cultpodcasts --datasource cultpodcasts-ds --all-playables # episode + TV/news sibling datasources (sibling WHERE changed too)
   ```
   The second command is a superset of the first: it updates `cultpodcasts-ds`, then the siblings. `--update-existing` always adds any missing `EpisodeSearchRecord` index fields first. `--all-playables` also runs CreateOrUpdate on the sibling **indexers**, which rewrites their schedule, and deletes a leftover Film pull datasource and indexer (films are pushed by FilmSearchPusher). Neither is harmful, but know they happen.
   Run it between :15 and :55 past the hour. That keeps it clear of the app Indexer's `Hourly` (:03) and `HourlyCatchUp` (:08) starts. The new query takes effect at the next Azure Search pull run, which happens at about :15 and :45.
   Whether an indexer reset is needed depends on which way the WHERE clause changed. The datasources use `HighWaterMarkChangeDetectionPolicy("_ts")` and have **no deletion-detection policy**:
   - **Stricter clause** (e.g. restoring the `podcastRemoved` guard): no reset is needed for future pulls. But documents **already in the index** that the new clause excludes are **not removed**; the indexer just stops sending them. Count them first with a read-only search query. Then delete them from the index separately, as the Api does on removal, or with a targeted delete. That delete is a production write and needs Jon's explicit OK. Re-check the count afterwards.
   - **Looser clause** (e.g. the `parentRemoved: null` = not-removed arm, or a newly included kind): documents whose `_ts` is older than the high-water mark are never pulled, so a reset **is** needed. Add `--reset-indexer --indexer <episode indexer name>` (`--reset-indexer` requires `--indexer`; the command throws without it). With `--all-playables` the sibling indexers are reset too. Touching (re-saving) the affected documents also works.
   Worked example: on 30 Oct 2026 the live `cultpodcasts-ds` was rewritten with #1152's SQL (`parentRemoved` only, no `podcastRemoved` arm). After #1174 restored the guard in code, the live datasource was updated on 31 Oct 2026 at 07:07 GMT with the post-#1172 SQL (guard included). A follow-up check found 0 removed-parent episodes left in the index. It was updated again at 19:13 GMT the same day for CBC Gem.
   After each such deploy, compare the live datasource's query (read-only, e.g. the Azure portal's data source JSON) with `EpisodeDataSourceQuery()`. Update it if the WHERE clause differs.
   **#1500 (curator-removed episode image) also changes the datasource SELECT, so the same update applies.** `EpisodeDataSourceQuery()` now projects `image` as `IIF(IS_DEFINED(e.imageRemoved) AND e.imageRemoved = true, "-", …)`. Order matters:
   - Publish CreateSearchIndex from `main`, then run `CreateSearchIndex --update-existing --index cultpodcasts --datasource cultpodcasts-ds` **straight after the merge, before the Provision and Deploy workflow's Functions deploy finishes** (still inside the :15–:55 window). Once the new `api` app is live, a curator removing an image writes `imageRemoved: true` and the edit pushes `-` to search. That edit also bumps `_ts`, so until the datasource is updated the next scheduled pull (`cultpodcasts-indexer`) runs the old SELECT and writes `""` over the `-`, and clients fill an empty image with the YouTube thumbnail. Updating the datasource later does not repair those episodes, because the high-water mark has already passed them. D1 is not affected (it is built from `SearchEpisodeImage.From`).
   - Running it early is safe: the old apps never write `imageRemoved`, so the new `IIF` is a no-op for every existing document. No indexer reset is needed (the WHERE clause is unchanged, and each flagged episode gets a fresh `_ts` when it is saved).
   - **Closing check, after both the datasource update and the Functions deploy:** list the flagged episodes (read-only Cosmos `SELECT e.id, e.podcastName FROM e WHERE e.imageRemoved = true` on the Episodes container), then look each id up in the `cultpodcasts` index (read-only search query) and confirm `image` is `"-"`. Any that don't match (flagged inside the window) need a targeted re-push of just those ids, not a full indexer reset. That re-push is a production write and needs Jon's explicit OK. Re-run the check afterwards.
4. No app settings were added for the bridges, so none need removing.

**Result for #1151/#1152 (30 Oct 2026):** the read-only production audit at 14:41 GMT returned `0` on the Episodes container (with and without the `type` filter) and `0` on the TV-show-episode and news-report containers. DoD § F step F checks 1–5 passed; the PublicDatabase `update.ps1` preview ran clean 15:54–16:00 GMT (preview only, nothing published).

## Thin wrapper architecture

User-facing scripts specialize `-FunctionName`, resolve Azure target details via JSON/interactive prompts (`Resolve-DeploySettings.ps1`), then call `deploy-function-local.ps1` with the resolved `-ResourceGroup`, `-AppName`, `-StorageAccount`, and `-DeploymentContainer`.

All shared behaviour (dotnet publish, `New-LinuxFunctionAppZip`, blob upload to the bicep deployment container, `az functionapp restart`) lives in `deploy-function-local.ps1`. Do not duplicate that logic into wrappers.

## Script inventory

| Script | Status |
|--------|--------|
| `deploy-api.ps1` | **User-facing** — thin wrapper → `deploy-function-local.ps1 -FunctionName api` |
| `deploy-discover.ps1` | **User-facing** — thin wrapper → `-FunctionName discover` (**new file**, June 2026 — see note below) |
| `deploy-indexer.ps1` | **User-facing** — thin wrapper → `-FunctionName indexer` |
| `deploy-function-local.ps1` | **Internal** — publish, zip, blob upload, restart (shared by wrappers) |
| `Resolve-DeploySettings.ps1` | **Internal** — JSON load/save and interactive Azure target prompts |
| `AzureWebAppDeploy.ps1` | Helper — `New-LinuxFunctionAppZip` only |
| `publish-console-apps.ps1` | Console tools — not function deploy |
| `upload-discovery-model.ps1` | Upload discovery accept/reject model bundle to `discovery-models` blob container |
| `provision-storage-containers.ps1` | Create blob containers from `function-storage.bicep` (interim when CI provision is skipped) |
| `apply-discover-scorer-settings.ps1` | Apply `discover__scorer__*` on `discover-infra` when bicep not deploying |

### Discovery scorer model (blob)

Infrastructure creates container **`discovery-models`** on `cultpodcastsstg`. Discover function app settings (bicep) point `discover__scorer__*` at `current/` blobs. <!-- pragma: allowlist secret -->

**Feature-version bump:** deploy `discover-infra` first, wait until instances are on that build, then upload. A feature-version-2 bundle expects smoothed show features, `ShowSeenCount`, Platt-scaled probabilities, and the manifest threshold. Workers still on the previous binary load that zip with version-1 feature construction and the settings threshold, so probabilities and auto-hide are wrong until the new code is live. <!-- pragma: allowlist secret -->

**First-time scorer enablement** on a build that already understands the bundle: upload, then apply `discover__scorer__*` (bicep, or `apply-discover-scorer-settings.ps1` when bicep is not deploying). Do not use upload-then-enable for a feature-version bump. <!-- pragma: allowlist secret -->

```powershell
az login
.\scripts\upload-discovery-model.ps1 `
  -ModelDirectory "C:\path\to\analysis\model"
```

The script copies the live `current/` bundle to `archive/<ModelVersion>/` and waits until each copy reports success before it overwrites `current/` (`-SkipArchive` skips the copy). `-WhatIf` does not upload. A failed manifest check or a failed upload stops the script; it does not treat those as an empty live bundle.

Required blobs under `current/`: `discovery-accept.model.zip`, `discovery-accept.manifest.json`, `model.onnx`, `vocab.txt`, and `show-accept-rates.csv` (required for feature version 2; a version-1 bundle may omit the rates file). Optional: `training-metrics.txt`. Create the container first with `.\scripts\provision-storage-containers.ps1` if CI has not provisioned infrastructure. Flip `discover__scorer__Enabled` in bicep to enable auto-hide in production. <!-- pragma: allowlist secret -->

| `scripts/.deploy-local/` | Gitignored build artifacts |

### `deploy-discover.ps1` history

`deploy-discover.ps1` was **created in June 2026** as part of the thin-wrapper refactor. A git-history audit (`f6bded6b`) found **no prior version** of this file on `main` — it is not a restore of an older script. The discover app was always deployed via `deploy-function-local.ps1 -FunctionName discover` (or CI); the dedicated wrapper is new for parity with `deploy-api.ps1` and `deploy-indexer.ps1`.

## Session changes vs `main` (June 2026)

| Change | Verdict | Why |
|--------|---------|-----|
| `New-LinuxFunctionAppZip` | **KEEP** | Windows `Compress-Archive` uses backslashes; Linux `TrimEnd('\')` left a leading `/`. Both broke Flex hosts. |
| `Compress-Archive` → `New-LinuxFunctionAppZip` in `deploy-function-local.ps1` | **KEEP** | Same packaging helper on Windows and Linux. |
| `az functionapp restart` after blob upload | **KEEP** | Activates Flex package after blob upload; proven when OneDeploy fails from Windows. |
| Dot-source `AzureWebAppDeploy.ps1` once at script start | **KEEP** | Loads zip helper only. |
| SAS + `Invoke-WebAppZipDeploy` after blob | **REVERTED** | Session bloat; diverged from CI/bicep blob path; Kudu polling unnecessary. |
| Kudu polling / `Invoke-WebAppZipDeploy` in `AzureWebAppDeploy.ps1` | **REVERTED** | Only used by removed legacy scripts; not CI-equivalent. |
| `deploy-api.ps1`, `deploy-discover.ps1`, `deploy-indexer.ps1` | **REWRITTEN** | Thin wrappers with JSON/interactive Azure targets; no duplicate publish/zip logic. |
| `FunctionAppDeploy` mode (`az functionapp deploy --src-path`) | **UNCHANGED** | Pre-existing on `main`; non-default; 502 on Flex from Windows — use `FlexBlob` (default). |

## Agent guardrails

Enforced in [`.cursor/rules/deployment.mdc`](../.cursor/rules/deployment.mdc) (applies when editing `scripts/**/*.ps1` or this file).

1. **Never delete or rename `scripts/deploy-*.ps1`** without explicit user approval. User-facing entry points: `deploy-api.ps1`, `deploy-discover.ps1`, `deploy-indexer.ps1` → internal `deploy-function-local.ps1`.
2. **Do not change the deployment mechanism** (OneDeploy modes, blob upload flow, app settings, Kudu/SAS polling) unless the user explicitly asks.
3. **Do not run local Function deploy scripts** unless the user explicitly asks (or says **deploy functions & clis**). Merging to `main` is the normal production ship path via Actions.
4. **Prefer CI** — push to `main` and let `deploy.yml` run when Actions billing is healthy.
5. **Compare to `deploy.yml` and bicep first** — local script changes must be justified as "CI equivalent on Windows", not "new Azure integration".
6. **Never modify app settings** during code deploy.
7. **Read this file** before editing `scripts/`.
8. **Document** script changes here when behaviour changes.
9. **Production deploy truth** — before stating when prod was last released, use [production-deploy-truth.mdc](../.cursor/rules/production-deploy-truth.mdc): successful `deploy.yml` for Actions releases, or blob `lastModified` for script fallback. Never infer from Kudu alone or from a non-deploy Build workflow.
10. **Production execution truth** — before stating a scheduled run succeeded/failed/missed, query `AppRequests` per [production-execution-truth.mdc](../.cursor/rules/production-execution-truth.mdc). Never verdict from `AppTraces` or host-startup logs alone.

### June 2026 session incident

An agent session **wrongly deleted** `deploy-api.ps1` and `deploy-indexer.ps1` as "duplicates" and removed a session-created `deploy-discover.ps1` the user expected. **Never repeat.** All three thin wrappers were restored; see [`deploy-discover.ps1` history](#deploy-discoverps1-history) above.

## Auth0 validation on api-infra (prod + staging preview)

`api-infra` validates Bearer JWTs with `RedditPodcastPoster.Auth0` (`auth0__*` app settings). Production issuer is `https://auth.cultpodcasts.com/`.

Cloudflare **api-preview** uses staging Auth0 (`auth-staging.cultpodcasts.com`) and proxies the same token to `api-infra`. To accept those tokens:

| Setting | Purpose |
|---------|---------|
| `auth0__Staging__Trust` | Feature switch — `true` to trust staging; `false` (or omit) rejects staging JWTs even if staging URLs are configured |
| `auth0__Staging__Domain` | `auth-staging.cultpodcasts.com` (required when Trust is true) |
| `auth0__Staging__Issuer` | `https://auth-staging.cultpodcasts.com/` (required when Trust is true) |

Bicep sets the staging URLs and `auth0__Staging__Trust=true`. To disable staging trust without a code change:

```powershell
az functionapp config appsettings set -g AutomatedInfra -n api-infra --settings auth0__Staging__Trust=false
az functionapp restart -g AutomatedInfra -n api-infra
```

Signing keys are loaded at process start — restart after flipping the switch.



**Agents MUST use this before claiming prod is stale, current, or that a fix is/isn't live.**

### Normal path (Actions)

Merge to `main` triggers **Provision and Deploy** ([`deploy.yml`](../.github/workflows/deploy.yml)). That workflow deploys via `Azure/functions-action` to `api-infra`, `discover-infra`, and `indexer-infra`.

**Authoritative for Actions releases:** the `deploy.yml` run for the merge commit succeeded, including the app’s `*-deploy` job (`api-deploy` / `discover-deploy` / `indexer-deploy`).

```powershell
gh run list --repo cultpodcasts/RedditPodcastPoster --workflow=deploy.yml --branch main --limit 5
gh run view <run-id> --repo cultpodcasts/RedditPodcastPoster --json conclusion,status,jobs,headSha,url
```

Merge alone = deploy **triggered**, not yet proof of live code. In-progress run → say unconfirmed; failed job → not live. Latch / `deploy_allowed` failure → prefer `run_provision=true` (see § Provision latch); other failures → fallback scripts only if requested.

### Fallback path (local scripts)

When Actions is unavailable, or the user explicitly asks for script deploy / **deploy functions & clis**, `deploy-*.ps1` uploads `released-package.zip` to `cultpodcastsstg` and restarts the app. See [interim-deployment.md](interim-deployment.md). Do **not** use this path to circumvent `PROVISION_LATCH` unless the user explicitly asks for that break-glass **and** acknowledges incomplete infra (§ Provision latch).

**Authoritative for script releases:** blob `lastModified` + matching restart within ~60s.

| App | Container |
|-----|-----------|
| `indexer-infra` | `indexer-deployment` |
| `discover-infra` | `discovery-deployment` |
| `api-infra` | `api-deployment` |

```powershell
# Indexer (swap container for discover/api)
az storage blob show --account-name cultpodcastsstg --container-name indexer-deployment --name released-package.zip --auth-mode login --query "{lastModified:properties.lastModified, bytes:properties.contentLength}" -o json

# Corroborate: script always restarts within ~60s of upload
az monitor activity-log list --resource-group AutomatedInfra --start-time 2026-07-07T15:09:00Z --end-time 2026-07-07T15:14:00Z --query "[?contains(resourceId,'indexer-infra') && contains(operationName.value,'restart')].eventTimestamp" -o tsv
```

CI `functions-action` deploys do **not** update these blobs — an unchanged blob after an Actions deploy does not mean prod is stale.

**Never use alone:**

- `az webapp log deployment list` / Kudu deploy history
- Non-deploy GitHub **Build** workflow success
- Git commit time or PR merge without a successful `deploy.yml` (or script blob proof)
- `az functionapp restart` without Actions success or a matching blob upload

Cursor rule: [`.cursor/rules/production-deploy-truth.mdc`](../.cursor/rules/production-deploy-truth.mdc) (`alwaysApply: true`).

## Backfill (separate)

Discovery backfill is **not** part of deploy. When ready, see [discovery-backfill.md](discovery-backfill.md).

## Verify after deploy

```powershell
az functionapp function list -g AutomatedInfra -n discover-infra -o table
```

Expected for discover: `DiscoveryTrigger`, `Discover`, `Orchestration`.

## Edge API endpoint (`api__Endpoint`)

Functions and consoles call the Cloudflare Api Worker for M2M hero auto-promote (`POST /hero-curation/episodes`).

| Layer | Value |
|-------|--------|
| Committed source (`functions.bicep` param via KV, console `appsettings.json`) | Public host **`https://api.cultpodcasts.com`** as the documented default — **never** a personal `*.workers.dev` URL |
| Key Vault `cultpodcasts-deployment` secret **`Api-Endpoint`** | Deploy-time source for `api__Endpoint` (same pattern as other `@secure()` params in `functions.bicepparam`) |
| Live Azure app setting `api__Endpoint` | Literal string on `api-infra` / `indexer-infra` (and discover via core settings). May temporarily point at the Worker’s **workers.dev** host to bypass Free-plan **Bot Fight Mode**, which cannot be skipped with WAF custom rules on Free |

### Operators — set / change without putting the host in git

```powershell
# 1) Store (or rotate) in Key Vault — value is NOT committed
az keyvault secret set --vault-name cultpodcasts-deployment --name 'Api-Endpoint' --value 'https://api.cultpodcasts.com'
# Free-plan M2M bypass (optional): use the Worker workers.dev URL from `wrangler deployments list` / dashboard — do not paste it into the repo.

# 2a) Prefer next bicep provision (reads Api-Endpoint → literal app setting), or
# 2b) Apply immediately without git:
az functionapp config appsettings set -g AutomatedInfra -n api-infra --settings api__Endpoint="$(az keyvault secret show --vault-name cultpodcasts-deployment --name Api-Endpoint --query value -o tsv)"
az functionapp config appsettings set -g AutomatedInfra -n indexer-infra --settings api__Endpoint="$(az keyvault secret show --vault-name cultpodcasts-deployment --name Api-Endpoint --query value -o tsv)"
```

Local console override (Bot Fight testing only): `dotnet user-secrets set "api:Endpoint" "<host>"` — not `appsettings.json`.

**Long-term:** upgrade the zone to Pro and add a WAF skip for Bearer on `/hero-curation`, then set `Api-Endpoint` back to `https://api.cultpodcasts.com`. Detail: Api repo `docs/hero-curation-m2m-edge.md`.

**Consoles (#2023):** `Index` and `SubmitUrl` send the developer's own Azure CLI Entra token for hero curation, never an Auth0 token; see [Console-Apps/README.md](../Console-Apps/README.md#hero-promotion-sign-in-index-submiturl).

**Edge M2M token cache (#1917):** the `auth0client` token is cached process-wide (`Auth0ClientTokenCache`, singleton) until `expires_in` minus 60 s, single-flight, and dropped on a 401 from the Edge API. Auth0 Free caps M2M tokens at 1,000, and the uncached client minted about 18 a day (one per hero-promote). The fix takes effect on the next deploy; each fresh host process still mints one.

**Managed identity (#1918):** when `entra__Scope` is an `api://` scope (Key Vault secret `Entra-ApiScope`, required by provision), the api and indexer apps send their user-assigned identity's Entra token on the hero-curation `POST` and `GET` (and the D1 search writer) instead of the Auth0 token. Any other value, such as `off`, means Auth0. The `az keyvault secret set` command, switch-on order, verification and rollback: [search-platform/sync-and-replication.md](search-platform/sync-and-replication.md#managed-identity-instead-of-auth0-1918).
