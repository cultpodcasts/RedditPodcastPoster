# Merge duplicate episodes (RPP #1471)

`POST episode/{podcastId}/{episodeId}/merge` with body `{ "sourceEpisodeIds": ["…", "…"] }` merges one or more
duplicate episodes into the path episode (the **target**) in the **same podcast**. Curator-only (`curate` scope).

## v1 defaults

| Rule | Behaviour |
| --- | --- |
| Scope | Same podcast only; target is the path `episodeId` |
| Service links | `EpisodeServiceLinks.Move` — ids, urls and images move onto the target; source links are cleared in memory then the source row is deleted |
| Hard conflict | Different Spotify / Apple / YouTube / other link already on the target → **409** with detail; **nothing written** |
| Identical link | Treated as already held; cleared from the source; blank images on the target are filled from the source |
| Subjects | Source subjects the target lacks are added; subjects the curator removed from the target are not re-added |
| Persist | Target saved first (ETag); then target search upsert; then source search delete |
| Search delete fail | Stops with `failureIndexing`; **source Cosmos rows kept**; re-send resumes (film-merge style) |
| After search delete | Hard-delete source rows; `shortnerService.Delete` on sources (**no** short-link redirect) |
| CQRS | 202 with command outcome (`targetEpisodeId`, `mergedSourceEpisodeIds`); client GETs the target for the read model |

## Out of scope (companions / later)

- Api Worker proxy and website curator UI
- D1 / search-platform parallel deletes
- Field-by-field conflict picker (curator chooses which value wins)
- Short-link redirect from source id to target

## Statuses

| Status | When |
| --- | --- |
| 202 | Merged (`targetEpisodeId`, `mergedSourceEpisodeIds`) |
| 400 | No sources; target/source removed or held for approval; source id equals target |
| 404 | Podcast, target, or a source not found in this podcast |
| 409 | Target already has a different hard service link (`error` names the service) |
| 500 | Did not finish (`failureIndexing` when search failed); re-send resumes |

## Related

- Shared move helper: `EpisodeServiceLinks.Move` (`docs/submit-service-link-conflict.md`)
- Film merge (same failure model): `docs/move-episode-to-existing-film.md`
