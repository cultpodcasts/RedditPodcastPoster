# Elimination terms (admin routes, #1975)

Elimination terms are words or phrases that make the indexer drop a candidate episode: `PodcastFilter.Filter` skips an episode when its title or description (lower-cased) contains a term. They are one singleton document in Cosmos container `LookUps` (type `EliminationTerms`, id `D7B683EC-4948-44C4-B7BD-FB382CD3B1B6`, `terms: string[]`), read through `IEliminationTermsRepository`.

## Behaviour that matters

- A term is applied when the indexer runs. That includes **episodes already stored inside the indexing window**: a stored episode that matches is saved as removed (Jon, 24 Dec 2026: keep this). Older stored episodes are not touched. Deleting a term does not bring back episodes it removed. A backlog confirm filters only the episodes it adds or merges, and an enrich-only TV or news pass filters nothing.
- **Apply retroactively** (#2072, Jon, 25 Dec 2026): adding a term with `applyRetroactively: true` also marks older stored items removed. See below.
- Each host keeps the list for 5 minutes (`ExpiringEliminationTermsProvider`), so a change reaches a running Indexer or Api instance within that time, without a restart.
- `PodcastFilter` compares `title.ToLower()` with the stored term **as stored**. A mixed-case stored term can therefore never match. Every write through these routes stores the added term trimmed and lower-cased, de-duplicates case-insensitively, and lower-cases any legacy mixed-case entries already in the list. Existing entries keep leading and trailing spaces (a padded term matches a whole word).

## Routes (all `admin`; the list GET also takes MCP read callers)

| Route | Kind | Result |
|-------|------|--------|
| `GET elimination-terms` | Query | `200` `{ "terms": ["alpha", "beta"] }` (lower-cased, distinct, ordinal-sorted) |
| `POST elimination-terms` body `{ "term": "Bible Study", "applyRetroactively": false }` | Command | empty `202`; `400` `{ "error" }` for a bad term; `503` `{ "error" }` when the term was saved but its sweep could not be queued |
| `GET elimination-terms/{term}/matches` | Query (`admin` only) | `200` `{ "term", "episodes", "tvShowEpisodes", "newsReports" }`; `400` `{ "error" }` for a term that could not be added |
| `DELETE elimination-terms/{term}` | Command | empty `202` (a missing term is a no-op `202`); `400` for a bad term |

Commands never return the list: the client GETs it after the `202`. `409` means other admins changed the list concurrently on every attempt (nothing saved; retry).

Term rules on **add**: trimmed, **3 to 100 characters** (the 3-character floor is a safety default, because a 1-2 letter term would remove most episodes; Jon can change `EliminationTermsRules.MinTermLength`), not `.` or `..`, no `/`, `\` or control characters (the term is a route segment on `DELETE`; clients must URL-encode it). The list holds at most 500 terms; re-adding an existing term is still accepted at or over the limit.

**Remove** only requires a non-empty term, so legacy short terms can be removed. A legacy term that cannot be written in a path segment (contains `/` or `\`, control characters, or is `.` / `..`) cannot be removed through `DELETE` and needs a direct data fix.

**Legacy mixed-case terms are inert today** (`PodcastFilter` never matches them). They switch ON at the first write through these routes, which rewrites the whole list lower-cased, so review the list (GET) before the first add or remove.

**Follow-up (not in this PR):** the routes lower-case with `ToLowerInvariant`, while `PodcastFilter` lower-cases titles with culture-sensitive `ToLower()`. They can differ for some Unicode (for example Turkish dotted/dotless i). `PodcastFilter` is deliberately unchanged here.

## Apply retroactively

`applyRetroactively` is optional. Absent or `false` changes nothing beyond the list: the term applies within the index period only. `true` queues a background job (queue `elimination-term-sweep`), also when the term was already listed, so sending it again runs it again. The `202` means queued, not finished.

The job marks removed every stored podcast episode, TV episode and news report, of any age, whose lower-cased title or description contains the term (stored trimmed and lower-cased), and takes those items out of search first. Films are not swept, because terms never apply to films. It does not delete short links.

- **Deleting the term later does not restore anything.** A term deleted before its queued job starts is not applied.
- There is no status route. The job logs one Warning line per removed item and a closing count of episodes, TV episodes and news reports (`Elimination-term sweep for ...`).
- A failed job is retried by the queue (3 attempts, then `elimination-term-sweep-poison`). Items already removed are skipped, so a retry carries on. Send the add again to restart a poisoned job.
- `503` on the add means the term is saved but no job was queued: send the same request again.

### Match count

`GET elimination-terms/{term}/matches` (#2120; URL-encode the term) says how many stored items a retroactive add would mark removed now, per kind, with the sweep's own match rule, whether or not the term is listed. It changes nothing. Ask before saving with `applyRetroactively`, and do not save retroactively if it fails. It reads every stored item, so call it on demand, never per keystroke. Items indexed between the count and the sweep can change the number.

## Permissions

`admin` for all routes (Jon: admin, not curator). A caller holding only `curate` or `curate:supervised` gets `401`; `admin` is the JWT permission (or a configured `UserRoles` entry), checked through `ClientPrincipal.HasScope`. Pinned by `EliminationTermsControllerAuthTests`.

The news show, film and TV show GETs accept the same two MCP callers beside `curate` (#2142).

**MCP read (cultpodcasts/Api#455).** `GET elimination-terms`, and `GET title-casing-rules/{language}` in the same way, also accept an Api-audience token with `read:mcp` (the M2M client), or a token for the MCP resource (`<auth0__Audience without a trailing slash>/mcp`) carrying both `use:mcp` and `admin`. A `read:mcp` caller reading title-casing rules directly gets the whole document. `api-preview` uses its own MCP audience (`https://api-preview.cultpodcasts.com/mcp`), which is not accepted. POST, PUT and DELETE are unchanged. Pinned by `McpReadRouteRules`.

## Previews (trial runs, #2167)

Each works out what the write would do with the write's own rules and saves nothing. They take `admin` or `read:mcp` (a curator without `admin` is refused, as for the lists).

| Route | Trial run of | Result |
|-------|--------------|--------|
| `POST elimination-terms/preview` body `{ "term" }` | `POST elimination-terms` | `200` `{ term, wouldBeAccepted, wouldChange, added, removed, countBefore, countAfter, error? }`; `400` for a bad term |
| `POST elimination-terms/{term}/delete-preview` | `DELETE elimination-terms/{term}` | the same shape |
| `POST title-casing-rules/{language}/known-terms/{literal}/preview` body `{ pattern, options? }` | the known-term `PUT` | `200` `{ language, literal, wouldBeAccepted, wouldChange, before?, after?, error? }` |
| `POST title-casing-rules/{language}/known-terms/{literal}/delete-preview` | the known-term `DELETE` | the same shape |

Only the entries that would change are returned, never a whole list. A retroactive add is not counted here; `GET elimination-terms/{term}/matches` does that. TypeScript contracts: `EliminationTermPreviewResponse`, `KnownTermPreviewResponse`, `KnownTermPreviewEntry`.

## Concurrency

Writes are read-modify-write guarded by the Cosmos ETag (`IEliminationTermsRepository.Change`, up to 5 attempts, mutation re-run on each fresh read), so two admins adding at once keep both terms. The first write creates the document if it does not exist.

TypeScript contracts: `EliminationTermsResponse`, `AddEliminationTermRequest` (`[ExportContract]`).
