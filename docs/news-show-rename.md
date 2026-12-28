# Rename a news show (#1414)

`POST newsshow/name/{identifier}` (and the `{*identifier}` twin for a name containing `/`) renames a news show.
Admin only (`["admin"]`), body `{ "newName": "..." }` (`CatalogueRenameRequest`). It is a command: the response is the
`CatalogueRenameResponse` (search-index run-state), never the news show. GET `newsshow/{id}` afterwards.

The identifier is the show's guid or its (globally unique, case-insensitive) display name. The show's display name is
its canonical URL segment on the site (`/news/{organisation}/{show}`).

## What it does (the shared `CatalogueRenameService.Rename`)

1. Refuses an empty name (400), a name containing `/` (500, as the other kinds), a name another news show already has,
   compared case-insensitively (409), and an unknown identifier (404).
2. Records the redirect in the Cloudflare KV redirect namespace: key `newsshow/{old}`, value the bare new name
   (`CatalogueRedirectKind.NewsShow`). The key does not include the organisation: show names are globally unique and a
   name cannot contain `/`, so it cannot collide with `news/`, `tv/`, `film/` or a podcast key, and it stays correct if
   the organisation is renamed. The redirect is not written while another show still has the old name.
3. Copies the new name onto the show's reports (`newsShowName`), saved before the show. Only the show's own reports in
   its organisation are touched.
4. Writes only `name` and `fileKey` on the show, as a single Cosmos patch (`INewsShowRepository.PatchRename`), so the
   indexer's `lastIndexed` / `latestReleased` / `indexing` are never overwritten. The stored `fileKey` is kept unless it
   is empty or a placeholder (`IFileKeyAllocator.RepairIfUnusable`).
5. Patches `newsShowName` on the reports' existing Azure Search documents (no schema change, nothing new in Azure). `seriesName` is the organisation name for a report and is not touched. D1
   search picks the renamed reports up on its normal drip.

## Rename back

The loop guard is the same as for every other kind: a rename whose new key (`newsshow/{newName}`) is already a redirect
source is refused (400) and nothing is changed. So renaming A to B and then B back to A is refused while `newsshow/A`
exists. Remove the stale key from KV by hand first (no automatic clean-up, as for the other kinds).

The website reads `newsshow/{old}` to redirect `/news/{org}/{old}[/...]` (cultpodcasts website, #1414 S1).

## Creating a show whose name is a live redirect source (#1768)

`POST newsshow` (`NewsShowService.CreateAsync`) refuses a name that is a live `newsshow/{name}` redirect source. Otherwise
renaming A to B (writes `newsshow/A` -> `B`) and later creating a new show named A would send the new show's URLs to B.

- Same read and rule as the rename loop guard: `IRedirectService.FindLiveCatalogueRedirect(NewsShow, name)` shares
  `FindRedirectByKey` with `IsCatalogueRedirectSafe` (key compared ignoring case, invariant lower-casing, over `IRedirectStore.ReadAll`).
  Only `newsshow/` keys block: a podcast key, `news/`, `tv/` or `film/` key of the same name does not.
- Refused: **409** `{ message, retryable: false, redirectKey, redirectTarget }` naming the blocking key and where it points. Nothing is
  saved and no file key is allocated. Remove the stale key from KV by hand to free the name (no automatic clean-up).
- The check runs after the existing-name check (so an existing show still returns the 409 with that show, which the TV-to-news-show
  move relies on to resume) and before the file key is allocated and the show saved. The move's `RedirectConflict` maps to its Conflict.
- KV read fails: create is **refused, not blind**: **503** `{ message, retryable: true }`, nothing written. Precedent: the rename
  runs the same read and, when it throws, its catch returns Failed (500) and changes nothing; create differs only in giving a
  retryable 503 so the curator knows to resend.
- The command's success shape is unchanged (empty-ack style 202 with id/name/organisation).
- Organisation, TV show and film creation have the same gap with their own kinds: see the next section (#1787).

## Creating a news organisation, TV show or film whose name is a live redirect source (#1787)

Same rule as the news show create above, for the other catalogue kinds, through one shared guard
(`ICatalogueNameRedirectGuard.Check(kind, name)` in `Api.Services.Catalogue`, over `IRedirectService.FindLiveCatalogueRedirect`).
No creation site builds a key itself, so the rename loop guard and every create read the KV the same way (key compared ignoring case).

| Kind | Blocking key | Notes |
|------|--------------|-------|
| News organisation | `news/{name}` | Only `news/` keys block: a podcast key, `newsshow/`, `tv/` or `film/` key of the same name does not. |
| TV show | `tv/{name}` | `TvShow` renames and `TvShowToNewsShow` redirects share the `tv/` key space, so the one key covers both (#1790). |
| Film | `film/{name}` | Only `film/` keys block. Every film creation site shares `FilmMoveTarget.PrepareNewFilm` (name checks, existing-name match, then the redirect check, then the identity lookup), plus the identity-ids branch of `FilmCreateService` (#1791). |

Per site the order is: existing-name match first (an existing item of that name is joined or reported, so a resume that relies on
it keeps working and never reads the KV), then the redirect check, then file key allocation and save. A blocked name refuses with
the message `The name '{name}' is a live redirect source ('{key}' -> '{target}') ...`; an unreadable KV refuses with a retryable
message (fail safe, nothing written). How a refusal is reported depends on the caller:

- Move to news (`POST episode/{podcastId}/{episodeId}/news`, `POST podcast/{podcastId}/news`, `createOrganisation`): **409** with the
  move body plus `error`, and `redirectKey` / `redirectTarget` when blocked, or `retryable: true` when the store could not be read.
  Naming an existing organisation (by name or id) never reads the store.
- Move to TV show (`POST episode/{podcastId}/{episodeId}/tvshow`, `POST newsreport/{reportId}/tvshow`, `createShow`) and Attach as
  TV show trailer (`POST episode/{podcastId}/{episodeId}/tvshow-trailer`, `createShow`): **409** with the response DTO plus `error`,
  and `redirectKey` / `redirectTarget` when blocked, or `retryable: true` when the store could not be read. Naming an existing show
  (by id or name) and resuming never read the store; the attach checks before its trailer claim.
- Move to film (`POST episode/{podcastId}/{episodeId}/film`, `POST newsreport/{reportId}/film`), Attach as trailer with `createFilm`
  (`POST episode/{podcastId}/{episodeId}/trailer`) and Create film (`POST film`, by identity ids or by title): **409** with the response
  DTO plus `error`, and `redirectKey` / `redirectTarget` when blocked, or `retryable: true` when the store could not be read (the
  `film/` key is checked after the existing-name match and before a file key, the trailer claim or any save. On the title paths
  (Move to film, news report move, trailer attach, Create film by title) it is also before the identity lookup, so a refusal never
  spends a TMDB call; Create film by identity ids has already read TMDB before the name is known, so a refusal there only skips the
  file key and the save). A film that already has the name (409 with its `filmId`), a film that already has the
  episode or report id (a resume) and Move to an existing film by `filmId` never read the store. A cancelled check is **Failed**
  (Create film lets the cancellation propagate), before any write.
- Podcast kind transfer to news or to a TV show (queued): the job ends **Failed** and its failure reason is the message (result status
  Conflict, code `redirect-conflict`, or ServiceUnavailable, code `redirect-check-unavailable`; the key is `news/` or `tv/`
  by the target). A resumed transfer (the destination parent already exists under the podcast id) does not check, so it is never
  blocked. A cancelled check returns Failed before any write.

Slices: news organisation (#1788), TV show (#1790), film (#1791). The URL-submit creates are covered by #1792, below.

## URL-submit creates (#1792)

The URL-submit creation sites (`CatalogueKindSubmitter` for a film, a TV show or a news organisation made by a submit, and
`CatalogueParentFromOwnerCreator` for a staged commit's new organisation or TV show) call the same rule through
`ICatalogueParentNameGuard` in `RedditPodcastPoster.UrlSubmission`. Only the Api has the redirect store (the KV / Cloudflare
settings behind `IRedirectService`), so the guard is a seam: `AddUrlSubmission` registers `NoOpCatalogueParentNameGuard` (always Clear)
and the Api registers `CatalogueParentNameGuardAdapter` after it (replacing the default), which asks `ICatalogueNameRedirectGuard`.
Only the Api, and the `SubmitUrl` and `EnrichExistingEpisodes` console apps, call `AddUrlSubmission` (Discovery and the Indexer do not),
so the console apps get the no-op default and create parents **without** this guard. That is an accepted gap (a manual CLI, no redirect
store there). The guard protects the Api-initiated submit, staged commit and discovery curation, which all run in the Api.

- Order, per site: existing-parent / existing-film match first (an existing parent, a resume and a re-submit of a stored film never read
  the KV), then the guard, then the language gate, file key and save. A new parent whose name is taken (`NameTaken`) is reported before the guard.
- Blocked: the submit result is `Rejected` with `NameRedirectRefusal` (`Blocked`, message, `redirectKey`, `redirectTarget`). `POST submit-url`
  maps it to **409** `{ message, retryable: false, redirectKey, redirectTarget }`. Unreadable KV: `NameRedirectRefusal.Unavailable`, **503**
  `{ message, retryable: true }`. Nothing is written in either case (plan-only included). A cancelled check throws
  `OperationCanceledException` before any write (the Api reports Failed).
- A path that only knows `Rejected` (staged `stage`) still refuses with the message; discovery curation fails the item with the refusal text, stating "retry shortly" for an unreadable store and "not retryable" for a blocked name; a staged commit of a new
  organisation / TV show returns `RedirectConflict` / `RedirectCheckUnavailable` from `CatalogueParentFromOwnerCreator`, which the commit
  writer reports as a refusal, the lease reverting because no parent was written.
- `NewsShowService.CreateAsync` now calls the same shared guard (`CatalogueRedirectKind.NewsShow`) instead of its own copy of the read;
  its 409 / 503 mapping is unchanged.

## TV show moved to a news show: the `tv/{old}` redirect (#1770)

`TvShowNewsShowMoveService` (`POST tvshow/{id}/newsshow`) writes one KV redirect so old `/tv/...` URLs reach the news show:

| | |
|---|---|
| Kind | `CatalogueRedirectKind.TvShowToNewsShow` (built by `CatalogueRedirect.TvShowToNewsShow`) |
| Key | `tv/{old TV show name}` (the stored TV show name, raw) |
| Value | `news/{organisation name}/{news show name}` (raw display names, no percent-encoding; none of the three names may contain `/`, refused with 400 before anything is created) |
| Website | `kv-redirect.ts` (`movedToNews`): `/tv/{old}` goes to `/news/{org}/{show}`, `/tv/{old}/{id}` to `/news/{org}/{show}/{id}` with the TV episode short id re-prefixed as a news report id, query kept |

The key shares the `tv/` space with a TV rename (`CatalogueRedirectKind.TvShow`, bare value). Its loop guard looks at the
value, `news/{org}/{show}`: refused when that is already a redirect source.

Order, inside the move: the loop guard and the `/` name check run before anything is created (Conflict / BadRequest, nothing
written). The write happens after the news reports exist, search is swapped and the reports are re-read, and **before any TV
row is deleted**. If the write fails or is refused the move returns Failed with every TV row kept, so a re-send resumes (a
write after the TV show was deleted could not be retried: the re-send would find no TV show). The KV put is idempotent, so a
re-send, or a re-send after a completed move, leaves one identical key. A refused move writes no redirect. A TV show has no
parent organisation (one that belongs to an organisation is a NewsShow), so the organisation in the value is the move's
target organisation.

### Earlier TV renames are repointed (#1774)

A TV show may already have been renamed (`tv/A` -> `B`, a bare value, and then `B` moved to a news show, so `tv/B` ->
`news/{org}/{show}`). The website does not chain: `/tv/A` would redirect to `/tv/B` (a second hop) and `/tv/A/{id}` is
refused for a bare value (item paths redirect only for a `news/{org}/{show}` value), so it would 404. Right after the
`tv/{old}` write, and still before any TV row is deleted, `IRedirectService.RepointTvRedirects` rewrites every `tv/*` key
whose bare value is the old TV show name to the same `news/{org}/{show}` value, so `/tv/A`, `/tv/A/{id}`, `/tv/B` and
`/tv/B/{id}` are all one hop.

- One list read (`IRedirectStore.ReadAll`, the same list the loop guard reads) and one write (in batches of 500 above that); nothing is written when no key matches.
- The match is on the value, ignoring case (the loop guard also lower-cases), and only on keys under the `tv/` prefix. It is a fixed point over the one snapshot: a key whose value names the old TV show, or names a key already being repointed, is repointed, so a longer chain `tv/X` -> `A` -> `B` resolves in one hop too. Each key is repointed once, so a cycle cannot loop.
- The read returns every key or fails; a write is sent in batches of up to 500. Podcast, `news/`, `film/` and `newsshow/` keys, and `tv/*` keys with another value, are never touched.
- Idempotent: after a repoint the value is no longer the old name, so a re-send writes nothing more. The moved key `tv/{old}` and any key that would point at itself are skipped.
- A KV failure returns Failed with the TV rows kept (the earlier writes are idempotent, so a re-send resumes); cancellation propagates.

No per-show-in-organisation keys are written, and nothing is added to Azure.

## How the Api reaches the redirects (#2193)

The Api reads and writes redirects through the api Worker's `GET` / `PUT /private/redirects` (cultpodcasts/Api#541),
with the managed identity token and the `Redirects.ReadWrite` app role (Api `docs/entra-machine-writers.md`). There
is no Auth0 fallback and no call to `api.cloudflare.com`. A failed call throws; it is never an empty list.

The Worker reads KV through a binding, which can lag a write by about a minute. So each write is also noted in one
`LookUps` item (`RecentRedirectWrites`), and every read lays the last 10 minutes of writes over the Worker's list.
