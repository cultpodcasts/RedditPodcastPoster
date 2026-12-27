# Runbook: unpark the discovery classifier (#1123 / #1124)

Ordered ops runbook for shipping the retrained discovery accept/reject classifier (feature version 2, [#1123](https://github.com/cultpodcasts/RedditPodcastPoster/pull/1123)). Docs slice [#1839](https://github.com/cultpodcasts/RedditPodcastPoster/issues/1839) of [#1124](https://github.com/cultpodcasts/RedditPodcastPoster/issues/1124). Background on the scorer: [discovery-curation-api.md](discovery-curation-api.md) (ML scorer semantics).

**Status when written (2026-12-16):** #1123 is an open **draft** and stays one until Jon confirms. Nothing in this runbook has been run. Marker **[after #1123 merges]** means the file, parameter, setting or behaviour exists only on `feat/discovery-classifier-training-fixes` (head `a0ccf045`) and not on `main`. Everything unmarked was checked against `origin/main`.

## Who does what

| Marker | Meaning |
|--------|---------|
| **JON/OPS ONLY** | Production data export, blob uploads, deploys, retrain on production data, app-setting changes. Agents must not do these (and never without an explicit request in chat). |
| **Agent-doable** | Repo-only work: reading code and docs, tests, PR housekeeping, reading metrics files Jon supplies. |

Deploys follow `docs/deployment.md`: merge to `main` then `deploy.yml`. Local `scripts/deploy-discover.ps1` is the interim path only, and must not be used to get round a provision latch (see `AGENTS.md`, Provision latch).

## What is live today (`main`)

- Production runs the June 2026 feature-version-1 bundle in `cultpodcastsstg` / `discovery-models` / `current/`. Its manifest carries `ModelVersion` `"1"` (no feature version field, no calibration).
- `Infrastructure/functions.bicep` sets `discover__scorer__Enabled=true`, `BlobStorageAccountName`, `BlobContainerName=discovery-models`, `BlobPrefix=current`, `AutoHideThreshold=0.05`. `scripts/apply-discover-scorer-settings.ps1` mirrors those five settings (only when bicep is not deploying). `UseManifestThreshold` is in neither.
- `scripts/upload-discovery-model.ps1` on `main` does **not** archive: it overwrites `current/` blind. Params: `-ModelDirectory` (required), `-StorageAccount` (`cultpodcastsstg`), `-Container` (`discovery-models`), `-Prefix` (`current`). It requires `discovery-accept.model.zip`, `discovery-accept.manifest.json`, `model.onnx`, `vocab.txt`; `show-accept-rates.csv` optional.
- `DiscoveryTrainingExport` options: `-e/--export-path`, `-o/--output-path`, `-a/--analyze-only`, `--analysis-path`. `DiscoveryTrainingTrain` has `-s/--show-rates-path` and `--threshold` (default 0.05) and no metrics file.

## What #1123 adds [after #1123 merges]

- Train: `--target-recall` (default 0.97), `--threshold` (fixed, overrides target recall), `--include-hidden-rejects` (default off), `training-metrics.txt`; `-s/--show-rates-path` removed. Time-ordered split by discovery run (train 70% / calibration 10% / test 20%), Platt calibration, point-in-time smoothed show rates plus `ShowSeenCount`. Needs a fresh export: the CSV must have `episodeDescription` and `autoHidden` columns (export writes them after #1123).
- Manifest: `FeatureVersion` 2, `ModelVersion` like `2.20261023T2130Z`, `TargetRecall`, `AutoHideThreshold`, `LabelsFrom/To`, train/calibration/test row counts.
- Scorer: `DiscoveryScorerSettings.UseManifestThreshold` (default **true**). A feature-version-2+ manifest threshold overrides `discover__scorer__AutoHideThreshold`; version 1 bundles, or `UseManifestThreshold=false`, use the setting (`DiscoveryResultScorer.AutoHideThreshold`).
- Blob sync: feature version 2 requires `show-accept-rates.csv`; a missing file fails the sync instead of scoring with an empty table. The sync log line includes the `ModelVersion`.
- Upload script: copies live `current/` to `archive/<live ModelVersion>/` first (a `"1"` bundle becomes `archive/1.<trainedAt as yyyyMMddTHHmmZ>/`), waits for each copy to succeed, then uploads. New params `-ArchivePrefix` (default `archive`) and `-SkipArchive`; `-WhatIf` uploads nothing. Requires `show-accept-rates.csv` for feature version 2; uploads `training-metrics.txt` if present.
- #1123 also edits `docs/deployment.md` and `docs/interim-deployment.md` with the same deploy-then-upload order below.

## Disk space

The run is local: export, CSVs and model all land in one run folder. **Have 3 GB free** on that drive before starting.

| What | Size | Basis |
|------|------|-------|
| `episodes` + `discovery` export | about 1.0 GB on disk | An export of 24 Nov 2026: discovery 550 MB, episodes 390 MB. Discovery grows about 25 MB a month. |
| `analysis\` CSVs | allow 0.6 GB | Not measured. Assumed no larger than the export they are read from. |
| `model\` (MiniLM ONNX is kept twice: `onnx\` and the bundle) | about 0.2 GB | The download is about 90 MB (its published size, not measured here). |
| Release build of the three console apps | about 0.25 GB | Measured: `bin` and `obj` of CosmosDbDownloader, DiscoveryTrainingExport and DiscoveryTrainingTrain. |

The export holds production data. Delete the run folder once the new model is verified and no rollback needs it (the rollback uses the blob archive, not this folder).

## The export and production Cosmos

With `--only episodes,discovery` the export **reads only**. Episodes are never saved. `CosmosDbDownloader` does contain code that gives a discovery document with a blank `FileKey` one and saves it back to production Cosmos, but it checks every file key first and stops on a blank one ("File-key validation failed for Discovery Results"), so that save is not reached. If the run stops with that message, nothing has been written; fixing the data is a separate production write for Jon to decide. (Read from the code, not run.)

## Exact commands (JON/OPS ONLY)

PowerShell, from the repo root. Set `$run` to a new, empty folder outside the repo: the downloader refuses to overwrite files. Until #1123 is merged, first `git switch feat/discovery-classifier-training-fixes`.

```powershell
$repo = (Get-Location).Path
$run = '<new empty folder outside the repo>'
New-Item -ItemType Directory $run

# Step 4: export (writes episode\ and discovery\ under the current folder; see "The export and production Cosmos")
Push-Location $run
dotnet run -c Release --project "$repo\Console-Apps\CosmosDbDownloader" -- --only episodes,discovery
Pop-Location

# Step 6: training CSVs
dotnet run -c Release --project "$repo\Console-Apps\DiscoveryTrainingExport" -- -e $run -o "$run\analysis"

# Step 7: train (downloads MiniLM on first use)
dotnet run -c Release --project "$repo\Console-Apps\DiscoveryTrainingTrain" -- -c "$run\analysis\discovery-results.csv" -o "$run\model"

# Step 8: compare (Verification, step A) before anything else
Get-Content "$run\model\training-metrics.txt"

# Steps 9-11: merge #1123 on Jon's go, deploy Discover with deploy.yml, then Verification B

# Steps 12-13: archive and upload
az login
.\scripts\upload-discovery-model.ps1 -ModelDirectory "$run\model" -WhatIf
.\scripts\upload-discovery-model.ps1 -ModelDirectory "$run\model"

# Step 14: restart so the new model is loaded
az functionapp restart -g AutomatedInfra -n discover-infra
```

The upload script on `main` does not archive until #1123 is merged, so run steps 12 to 13 from an up-to-date `main` after the merge. CosmosDbDownloader finds Cosmos from its usual user secrets; the other two apps work on the local files.

## Order of operations

The order matters. #1124 originally listed "upload blob, then deploy". #1123's own docs say the opposite for a feature-version bump, and this runbook follows #1123: a version-2 bundle loaded by a worker still on the old binary is scored with version-1 features and the settings threshold, so probabilities and auto-hide are wrong until the new code is live. New code with the old version-1 bundle is the safe direction (the scorer branches on `FeatureVersion`). Not re-tested here.

### Phase 0 - Prepare (agent-doable)

1. Agent: confirm #1123 is review-acceptable and CI green on its current head, and that Jon has said to un-draft it. Un-drafting and merging happen only on Jon's go (#1124 option A). Check the gate per `AGENTS.md`.
2. Agent: run `dotnet test Class-Libraries/RedditPodcastPoster.Discovery.Tests` on the #1123 branch (Discovery.Tests contains the `BusinessRules` for training and the model round trip).
3. Jon decides the run date. Retrain, upload and Discover restart are one coordinated window (blob and code deploy are a pair).

### Phase 1 - Retrain and compare (JON/OPS ONLY, production data)

4. JON/OPS: take a fresh Cosmos export with `CosmosDbDownloader` (the export root is the `--export-path` below). `DiscoveryTrainingExport` needs BOTH an `episode` and a `discovery` folder under that root and throws `DirectoryNotFoundException` if either is missing, so export the episodes and discovery containers (`CosmosDbDownloader --only episodes,discovery`), not `discovery` alone.
5. JON/OPS: build the console apps from the #1123 branch (or after merge, `main`). Pre-merge, the new options do not exist on `main`; either run from the branch or wait for merge.
6. JON/OPS: `DiscoveryTrainingExport -e <export-root> -o <analysis-dir>` writes `discovery-results.csv` and `discovery-episode-joins.csv`.
7. JON/OPS: `DiscoveryTrainingTrain -c <analysis-dir>\discovery-results.csv -o <model-dir>` (add `--target-recall`, `--threshold` or `--include-hidden-rejects` only deliberately; defaults are 0.97, chosen threshold, hidden rejects excluded). Model dir gets zip, manifest, `show-accept-rates.csv`, `training-metrics.txt`; MiniLM ONNX is downloaded unless `--skip-download`. The console prints the metrics file at the end.
8. JON/OPS (agent can read the files if Jon provides them): compare against the June model, see Verification, step A. Stop here if the new model is not better. Nothing is uploaded or deployed on a failed comparison.

### Phase 2 - Code first (JON/OPS ONLY for the deploy)

9. Jon: un-draft #1123 and take it through the normal review gate; merge only on his go (agent-doable up to the merge button; the merge itself is Jon's call).
10. JON/OPS: deploy Discover (`discover-infra`) from `main` via `deploy.yml`. It is code-only; app settings are not changed (`UseManifestThreshold` defaults to true, so no new setting is needed). Wait until running instances are on that build. At this point the live v1 bundle is still served and behaves as before (settings threshold 0.05).
11. JON/OPS: after the next discovery run, run the checks in Verification, step B, against the old bundle.

### Phase 3 - Archive and upload (JON/OPS ONLY)

12. JON/OPS: `.\scripts\upload-discovery-model.ps1 -ModelDirectory <model-dir> -WhatIf` first. [after #1123 merges] `-WhatIf` uploads nothing, but it still needs `az login` and still downloads the live `current/` manifest (to name the archive folder); archive copies are only described, not made.
13. JON/OPS: run it for real: `az login` then `.\scripts\upload-discovery-model.ps1 -ModelDirectory <model-dir>`. [after #1123 merges] It first copies the live `current/` bundle to `archive/<live ModelVersion>/` and waits for each copy; only then does it overwrite `current/`. Do not pass `-SkipArchive`. The script archives only the blobs that exist under `current/` (from its list: zip, manifest, `model.onnx`, `vocab.txt`, `show-accept-rates.csv`, `training-metrics.txt`), so what the June bundle held decides what lands in the archive; the June bundle probably has no `show-accept-rates.csv` or `training-metrics.txt` (unverified). Check `archive/<old version>/` against what `current/` held before moving on. (The `main` script has no archive step: if for some reason the upload is run before #1123 is merged, copy `current/` aside by hand first, otherwise the June bundle is lost.)
14. JON/OPS: restart `discover-infra` so warm workers drop the cached model; Discover syncs the bundle once per process, so otherwise a new model waits for the next cold start. (From #1123's `interim-deployment.md`.)

### Phase 4 - Verify (see below), then close out

15. JON/OPS (agent can read logs Jon pastes): run the post-deploy checks.
16. Agent: update #1124 with the outcome and close it; do not close it before step 15 passes.

## Verification

### A. `training-metrics.txt` (before anything is shipped)

[after #1123 merges] The file reports, in this order: model version and feature version; label date range; train/calibration/test rows (split by discovery run); train accept rate (show-rate prior); test accepted count and rate; AUC, PR-AUC, log-loss; the chosen hide threshold and how it was chosen (target recall on the calibration slice, or fixed); test shown/hidden/precision/recall at that threshold; the unseen-shows line (rows from shows with no prior history, with their recall and precision); a table of shown/hidden/precision/recall at thresholds 0.02, 0.05, 0.1, 0.2, 0.3, 0.5 and the chosen one. The manifest records the same precision/recall at threshold (`TestPrecisionAtThreshold`, `TestRecallAtThreshold`).

What can and cannot be compared with the June model:

- The June bundle has no `training-metrics.txt`. Its manifest holds only `TestPrecisionAtThreshold` and `TestRecallAtThreshold` (threshold 0.05), measured on a different, non-run-split test set, so those two figures are the only June numbers on record and are not a like-for-like benchmark against the new model's test slice.
- Not comparable (June has no such figure): hidden share, unseen-shows recall, AUC, PR-AUC, log-loss (and June's probabilities were not calibrated).
- Checks on the new model alone: recall at the chosen threshold should be near the target (default 0.97) on the test slice (a large drop from the calibration-slice target means the threshold does not hold up out of sample); the unseen-shows line (a low recall means new shows get hidden); row counts and `LabelsFrom/To` match the export just taken; the "no row has an episode description" warning did not print (the CSV predates the description columns).
- Judge June versus new only by the two manifest figures, read as indicative, and say so when reporting.

No pass/fail criteria exist in the repo (open question for Jon below).

### B. After the code deploy (step 11) and after the upload + restart (step 15)

**A healthy start logs nothing.** Discover keeps `RedditPodcastPoster` at `Warning` (`Cloud/Discovery/host.json`, `Logging__LogLevel__RedditPodcastPoster` in `functions.bicep`), so the `Information` lines `Loaded discovery accept model ...`, `Discovery scorer enabled ...` and `... ready from blob cache` never appear. Their absence is not a failure. The loaded model version and threshold cannot be read from the logs.

The scorer loads on first use, so check after a discovery run has happened:

- No warnings or errors from it: `Failed to sync discovery scorer model from blob storage`, `Discovery scorer files missing`, `Discovery scorer enabled but neither ... is configured`, `requires '...show-accept-rates.csv' but it is missing` [after #1123 merges], `Discovery scorer failed for result`.
- New discovery results carry **varied** `acceptProbability` values. A scorer that is off, did not load or failed on a result lets it through with **exactly 1 (100%)**, not with an empty value, so a run where every new result reads 100% means nothing was scored.
- After the upload: the manifest under `current/` is the new one (`ModelVersion` `2.<yyyyMMddTHHmmZ>`, as the upload script printed). This shows what was uploaded, not what a worker loaded; the restart in step 14 is what makes it load.
- In the curation UI, the share of new results with `autoHidden=true` should be near the training run's hidden share, and the hidden items should be ones curators would reject. Watch it for a few runs; stored results keep the score they were given at ingest (both fields persist on each `DiscoveryResult`).
- Unknown/unverified here: any App Insights query or dashboard for scorer health; none is defined in the repo docs.

## Rollback

All JON/OPS ONLY.

1. **Restore the archived bundle (the real rollback).** Copy every blob under `archive/<previous ModelVersion>/` back over `current/` in `discovery-models` (whatever the archive holds; for June, the files the June bundle had, see step 13). Blobs the new bundle added that the old one lacked (`show-accept-rates.csv`, `training-metrics.txt`) stay in `current/` unless removed; the version-1 path does not require them, then restart `discover-infra`. This is the method in #1123's `interim-deployment.md`. For the June bundle the folder is `archive/1.<trainedAt yyyyMMddTHHmmZ>/`. The new code reads a version-1 bundle correctly (settings threshold), so the code does not need rolling back.
2. **Threshold only (partial, stopgap).** Set `discover__scorer__UseManifestThreshold=false` and restart. A feature-version-2 model then hides at `discover__scorer__AutoHideThreshold` (0.05 from bicep) instead of the manifest threshold. This does not restore June behaviour: the calibrated v2 probabilities are on a different scale, so 0.05 is not the same hide share. The setting is not in bicep or `apply-discover-scorer-settings.ps1`; if it is set by hand it will not survive a bicep deploy that rewrites settings, so remove or record it. (Setting name inferred from the other `discover__scorer__*` keys and the `DiscoveryScorerSettings` property; not tested.)
3. **Switch the scorer off.** `discover__scorer__Enabled=false` (or `.\scripts\apply-discover-scorer-settings.ps1 -Enabled false`, which re-applies the five known settings) stops new results being scored and auto-hidden. bicep sets it `true`, so a provision will turn it back on.
4. **Already-stored results are not rewritten** by any of the above. Items auto-hidden by the bad model stay `autoHidden=true` in Cosmos. `Console-Apps/DiscoveryScoreBackfill` is not a general rescore: it takes `--all-unprocessed` (only unprocessed discovery documents) or `--document-ids`, and unless `--dry-run` is given it overwrites `AcceptProbability` and `AutoHidden` on every result in those documents and saves them. Whether to use it after a bad model is Jon's decision (production write).
5. If a deploy is blocked by the provision latch, do not bypass it (see `AGENTS.md`).

## Open questions for Jon

- Order: this runbook uses code-first (per #1123's docs), reversing the "upload blob, then deploy" wording of #1124. Confirm.
- Option B in #1124 (merge with the flag off) is not a clean flag-off: the flag only changes which threshold is used, and a v2 bundle still changes features and probabilities. Merging with the old bundle still live (step 10) is the real "code first" state.
- Whether `UseManifestThreshold` should be added to bicep and `apply-discover-scorer-settings.ps1` so the rollback in step 2 is a documented setting.
- Pass/fail criteria for the metrics comparison (none exist in the repo; only the two June manifest figures are available to compare).
