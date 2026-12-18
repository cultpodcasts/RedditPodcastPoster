# Undo an episode attach (`undo-attach`, #1876)

The one-off batches (YouTube-alternate, film-trailer and TV-show-trailer attaches) hard-delete the podcast episode row. This route
puts one episode back and removes the attach from its target. It is a **command**: it returns a 202 outcome, never the
episode or target (CQRS); the client GETs the episode afterwards.

## Route

`POST episode/{podcastId}/{episodeId}/undo-attach` - scope **`admin`** (it writes a client-supplied row; `DELETE episode` is also admin).
No new Auth0 permission: `admin` already exists. Deploy order: this Function first, then the Api Worker route.

Body:

```json
{
  "attachKind": "YouTubeAlternate | FilmTrailer | TvShowTrailer",
  "targetKind": "Episode | TvShowEpisode | Film | NewsReport | TvShow",
  "targetId": "<guid>",
  "episode": { "...": "the episode row exactly as in the downloader dump (episode/<id>.json)" }
}
```

`TvShow` is valid only for `TvShowTrailer`; `Film` for `FilmTrailer` (or an alternate on a film). The row is taken as raw JSON and read with the persistence
serializer options (`IJsonSerializerOptionsProvider`, the same as `CosmosDbDownloader` / `CosmosDbUploader`), so posted state, UTC `Z`
date-times and every other field come back verbatim (#1898: the posted flags travel in the dump row).

202 outcome: `{ episodeId, targetId, name, failureIndexing, targetReverted, unrevertedTargetLinks, unrevertedTargetSubjects }`.

| Status | When |
|---|---|
| 202 | Undone (or resumed) |
| 400 | body invalid; route ids differ from the row; row `removed`; target `removed` |
| 404 | podcast or target missing |
| 409 | `reason`: `AlreadyRestored` (row exists, target holds no proof), `NotAttached` (no alternate/trailer for the episode), `Mismatch` (dump YouTube id / trailer url differs from the target's), `IdentityInUse` (id is already a TV episode, film or news report: a move, not an attach), `HeldByAnother` (a YouTube id of the row is held by another item; names the holder) |
| 500 | step failed; `failureIndexing: true` when Azure search failed. The row is kept; re-sending resumes |

All refusals happen before any write.

## Order (crash-safe, idempotent)

1. Validate and refuse.
2. `IEpisodeRepository.Save` the row (not `TryReplace`, so homepage counters and the podcast's latest release are re-applied). Skipped when the row exists (resume).
3. Upload the restored episode and the target (as it will be without the proof) to Azure search. A failure is a 500 with the proof still on the target, so a re-send resumes.
4. Remove **only** that episode's alternate (stamped `sourceEpisodeId`) or trailer (id = episode id) from the target, ETag-guarded (3 attempts for the repository-with-ETag targets; `Update` for films and TV shows); then mirror the episode and target to D1 (best effort).
5. Overwrite the short link back to `{podcast}/{id}` with `IShortnerService.Restore` (best effort; `Write` is create-if-absent and would not undo a redirect).

## Not reverted (reported)

- Service links and subjects an alternate attach merged into the target are not recorded, and a link the target already held cannot be told from one the merge added.
  They are reported in `unrevertedTargetLinks` / `unrevertedTargetSubjects` (service keys / subjects present on both) for the curator to check. The batches so far are YouTube-only.
- A `promoteYouTubeId` is a separate PATCH and is reverted by its own PATCH.
- A TV show created by the attach is never deleted (no delete route; hide it with a PATCH if wanted).
- Trailer claims (`LookUps`, TTL 7 days) are not released: re-attaching to the same target resumes; to a different target gets a 409 until the TTL ends.
- Same-id moves (film create, TV move, news move) and tombstones are out of scope (v2).

## Batch run-sheet rollback line

Take the episode's row from the pre-apply downloader dump, then:

```
POST episode/{podcastId}/{episodeId}/undo-attach
{ "attachKind": "YouTubeAlternate", "targetKind": "NewsReport", "targetId": "<target>", "episode": <contents of episode/<id>.json> }
```

then `GET episode/{podcastId}/{episodeId}`, and check `unrevertedTargetLinks`. A 409 `AlreadyRestored` means nothing more to do.
