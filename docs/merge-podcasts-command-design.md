# Podcast merge command: job, lock, backup and undo (#1921, proposed)

**Status: agreed by Jon on 27 Dec 2026 (all proposed answers, recorded on #1921).** Built so far: the two containers and their stores (#2179), and the command and its job (#2180). Undo (#2181) is not built. The preview that exists is in [merge-podcasts.md](merge-podcasts.md).

## In one paragraph

Merging podcast B (source) into podcast A (target) moves or merges B's episodes into A, then soft-removes B. It runs as a background job. Before it writes anything it saves a copy of every row it is going to touch. Undo puts back only what that merge changed, and leaves alone anything edited since.

## Routes (admin)

| Route | Kind | Answer |
| --- | --- | --- |
| `POST podcast/{targetId}/merge` `{ sourceId }` | command | 202 `{ mergeId, statusPath }` |
| `GET podcast/{targetId}/merge/{mergeId}` | query | job state and counts |
| `POST podcast/{targetId}/merge/{mergeId}/undo` | command | 202 `{ statusPath }` |

## Refused before any write

- Same podcast, either one removed, or either one unknown.
- The preview, run again by the command, has any `Conflict`. The curator resolves those first with the existing routes.
- A kind transfer or another merge holds either podcast.

`LeftBehind` rows (removed or held episodes) do not refuse the merge. They stay on B, which is removed afterwards.

## Lock

- One marker per podcast in `LookUps`, shaped like `ParentKindTransferLock`: heartbeat, stale take-over, its own `ttl`. Both podcasts are claimed, lowest id first. Kind transfer and merge must each refuse the other's marker.
- The job also holds the indexing lease (`ParentIndexingLease`) on both, so the hourly indexer does not write during the merge.
- A submit can still add an episode to B while the job runs. Before removing B, the job reads B's episodes again and stops as `Incomplete` if a new one appeared. Re-sending takes it in.

## Job

- One document per merge, with a 7-day `ttl`, in a new `ParentMergeJobs` container. States: `Queued`, `Running`, `Completed`, `Failed`, `Incomplete`, `Undoing`, `Undone`.
- Driven by a queue message, like the kind transfer. Every step is safe to run twice, so a restart resumes.

## Backup

- A new `ParentMergeBackups` container, partitioned by `mergeId`, one document per saved row: both podcast documents, every B episode to be moved or merged, and every A episode to be merged into.
- Written in full and read back **before the first write**. If that fails, the merge does not start.
- Each row also records what the merge then did to it: the action, the target id, the exact links and subjects added to A, and the version (ETag) of the row after the merge wrote it.
- Proposed retention: 90 days, set as the item `ttl`. It is in the downloader backups, and not in search or the public database.

## Order for each episode

| Action | Steps |
| --- | --- |
| Move | save under A (same id) -> search and D1 upsert -> delete B's row -> rewrite short link |
| Merge | add B's links and subjects to A's episode and carry post state (`PostStateCarry.Carry`), ETag save -> search and D1 upsert -> delete B's row from Cosmos, search and D1 -> redirect the short link to A's episode |

A failed search write stops the job before B's row is deleted. After the last episode: mark B `removed` and record `mergedInto = A`. B is never deleted. Website redirects from B's pages are the website slice.

## Undo

Runs under the same lock, newest step first, from the backup.

| What the merge did | Undo does |
| --- | --- |
| Removed B | restores B's saved document |
| Moved an episode | saves it back under B and deletes it from A, then search, D1 and short link |
| Merged an episode | restores B's row, and takes off A's episode only the links and subjects the backup says the merge added |
| Carried post state onto A | leaves it. Lowering a flag could post the same item twice |

An item changed since the merge (its version differs) is **not** touched. It is listed in the job result for the curator.

## Not covered

- Copying B's settings onto A. The preview lists the differences and the curator edits A.
- News shows and TV shows. The same job shape is intended for them later.
- Two B episodes that duplicate each other and match nothing in A. Both move.

## Decisions (Jon, 27 Dec 2026)

Each question below was answered with the proposed option.

1. **Conflicts:** refuse the whole merge until they are resolved (proposed), or merge the rest and leave B in place?
2. **Backup retention:** 90 days (proposed), longer, or for ever?
3. **Changed since the merge:** skip and report on undo (proposed), or overwrite?
4. **Post state on undo:** keep it (proposed)? This means an undone merge can leave A's episode marked as posted.
5. **Old links:** redirect B's podcast pages and short links to A (proposed)?
