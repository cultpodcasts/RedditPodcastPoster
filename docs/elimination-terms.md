# Elimination terms (admin routes, #1975)

Elimination terms are words or phrases that make the indexer drop a candidate episode: `PodcastFilter.Filter` skips an episode when its title or description (lower-cased) contains a term. They are one singleton document in Cosmos container `LookUps` (type `EliminationTerms`, id `D7B683EC-4948-44C4-B7BD-FB382CD3B1B6`, `terms: string[]`), read through `IEliminationTermsRepository`.

## Behaviour that matters

- A term affects episodes **at index time only**. Adding one does **not** remove episodes that are already indexed (a retroactive sweep would be its own reviewed batch).
- Each host reads the list once (cached `IAsyncInstance<IEliminationTermsProvider>`), so Indexer / Api instances pick up a change when they next start.
- `PodcastFilter` compares `title.ToLower()` with the stored term **as stored**. A mixed-case stored term can therefore never match. Every write through these routes stores terms trimmed and lower-cased, de-duplicated case-insensitively, and re-normalises any legacy mixed-case entries already in the list.

## Routes (all `admin`; the GET also takes MCP read callers)

| Route | Kind | Result |
|-------|------|--------|
| `GET elimination-terms` | Query | `200` `{ "terms": ["alpha", "beta"] }` (lower-cased, distinct, ordinal-sorted) |
| `POST elimination-terms` body `{ "term": "Bible Study" }` | Command | empty `202`; `400` `{ "error" }` for a bad term |
| `DELETE elimination-terms/{term}` | Command | empty `202` (a missing term is a no-op `202`); `400` for a bad term |

Commands never return the list: the client GETs it after the `202`. `409` means other admins changed the list concurrently on every attempt (nothing saved; retry).

Term rules on **add**: trimmed, **3 to 100 characters** (the 3-character floor is a safety default, because a 1-2 letter term would remove most episodes; Jon can change `EliminationTermsRules.MinTermLength`), not `.` or `..`, no `/`, `\` or control characters (the term is a route segment on `DELETE`; clients must URL-encode it). The list holds at most 500 terms; re-adding an existing term is still accepted at or over the limit.

**Remove** only requires a non-empty term, so legacy short terms can be removed. A legacy term that cannot be written in a path segment (contains `/` or `\`, control characters, or is `.` / `..`) cannot be removed through `DELETE` and needs a direct data fix.

**Legacy mixed-case terms are inert today** (`PodcastFilter` never matches them). They switch ON at the first write through these routes, which rewrites the whole list lower-cased, so review the list (GET) before the first add or remove.

**Follow-up (not in this PR):** the routes lower-case with `ToLowerInvariant`, while `PodcastFilter` lower-cases titles with culture-sensitive `ToLower()`. They can differ for some Unicode (for example Turkish dotted/dotless i). `PodcastFilter` is deliberately unchanged here.

## Permissions

`admin` for all three routes (Jon: admin, not curator). A caller holding only `curate` or `curate:supervised` gets `401`; `admin` is the JWT permission (or a configured `UserRoles` entry), checked through `ClientPrincipal.HasScope`. Pinned by `EliminationTermsControllerAuthTests`.

**MCP read (cultpodcasts/Api#455).** `GET elimination-terms`, and `GET title-casing-rules/{language}` in the same way, also accept an Api-audience token with `read:mcp` (the M2M client), or a token for the MCP resource (`<auth0__Audience without a trailing slash>/mcp`) carrying both `use:mcp` and `admin`. A `read:mcp` caller reading title-casing rules directly gets the whole document. `api-preview` uses its own MCP audience (`https://api-preview.cultpodcasts.com/mcp`), which is not accepted. POST, PUT and DELETE are unchanged. Pinned by `McpReadRouteRules`.

## Concurrency

Writes are read-modify-write guarded by the Cosmos ETag (`IEliminationTermsRepository.Change`, up to 5 attempts, mutation re-run on each fresh read), so two admins adding at once keep both terms. The first write creates the document if it does not exist.

TypeScript contracts: `EliminationTermsResponse`, `AddEliminationTermRequest` (`[ExportContract]`).
