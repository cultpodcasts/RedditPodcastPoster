# Create a film from a TMDB / IMDb identity

RPP #1413. A film used to exist only by moving an episode into it (`POST episode/{p}/{e}/film`, or the news-report
equivalent). When a channel uploads only the trailer of a film the catalogue does not have, the trailer had nowhere to
go: moving the trailer into a new film would make the trailer the film's main video. `POST film` creates the empty
film first; the trailer then attaches with `POST episode/{p}/{e}/trailer { "filmId": ... }`
([film-trailers.md](film-trailers.md)).

## Route

`POST film`, curate scope. Code: `FilmController.Create`, `PostFilmCreateHandler`, `FilmCreateService`.

Body (all optional, but give ids or a title):

| Field | Meaning |
| --- | --- |
| `tmdbId` | TMDB movie id |
| `imdbId` | IMDb title id, `tt` then digits |
| `title` | The film name. With ids it overrides the identity title. With no ids it is the title to look up |
| `publisher` | Overrides the identity's publisher |
| `identityDecision`, `selectedIdentityKey` | The identity-prompt answer (`select` with `tmdb:<id>`, `continue`, `cancel`), the same as Move to film |

## Behaviour

- **With ids:** a film that already has the TMDB or IMDb id is a **409** carrying that film's `filmId`, before any
  TMDB call. Otherwise the TMDB movie is read (`IIdentityMetadataEnricher.FetchFilmAsync`; none is **404**, except for
  an IMDb id sent alone, below). An IMDb-only
  request learns its TMDB id from that read and is checked against it too.
- **With both ids:** the read uses the TMDB id, so the IMDb id is looked up as well and must resolve to the same TMDB
  movie. A different movie is a **400** (`tmdbId and imdbId identify different films`) and nothing is written. An IMDb
  id TMDB does not know is a **404**, because the pair cannot be verified.
- **IMDb id alone that TMDB does not have:** the id is looked up in IMDb's suggestion feed
  (`IImdbSuggestionClient`), so a film only IMDb lists can still be created. The film takes IMDb's title (or the request
  title) and year, stores the IMDb id and no TMDB id, and has no description, runtime or image until they are filled;
  alternative titles stay never-set so a later TMDB id can fill them. The feed must return that exact id, else **404**
  (also when the feed fails). Types `movie`, `tvMovie`, `tvSpecial`, `short` and `video` are films; anything else is a
  **400**.
- **IMDb id alone while TMDB cannot be read** (error status, timeout, network fault, missing key): **503**
  `{ error, retryable: true }`, IMDb is not asked and nothing is written. Only TMDB answering with no movie reaches the
  fallback above (`IIdentityMetadataEnricher.ReadFilmAsync`, #2118).
- **With a title and no ids:** the same identity gate as Move to film (`FilmMoveTarget.PrepareNewFilm`). A confident
  match supplies the ids. An ambiguous match is a **200** with `identityDecision` and nothing is written. Re-POST with
  `select` / `continue` / `cancel`.
- **No identity found for a title:** if the lookup supplies no TMDB or IMDb id (nothing matched, or the lookup failed)
  the response is a **404** and nothing is written, because a blank film would hold the name-derived id and a re-send
  could never complete it (the name would clash). `identityDecision: "continue"` is the curator's explicit opt-in to a
  film with no identity.
- **Name:** the request title, else the identity title. No `/`. A request title containing `/` (or an empty
  identity-derived name) is a **400**; the request title is checked before any TMDB or Cosmos call. A film with the same
  name (case-insensitive) is a **409** with that film's id. A name no film holds is then checked against the live
  `film/{name}` redirects (`ICatalogueNameRedirectGuard`, #1791), on both the ids and the title path, before the identity
  lookup (title path), a file key or the create: a blocked name is a **409** `{ error, redirectKey, redirectTarget }` and an
  unreadable redirect store is a **409** `{ error, retryable: true }`; nothing is written. A name an existing film holds
  never reads the store. See [news-show-rename.md](news-show-rename.md#creating-a-news-organisation-tv-show-or-film-whose-name-is-a-live-redirect-source-1787).
- **Release and other fields** come from the identity through `IdentityMetadataFill` (the Move to film / film PATCH
  fill, #1410, #1430): the TMDB release date, or the year when TMDB only has a year, plus description, runtime, image,
  publisher and alternative titles. A field the curator sent is kept.
- **Empty film:** no services, trailers or episode, so it starts with no playable link. It is indexed with
  `CataloguePlayableSearchDocument.For(film)` and renders without a main video.
- **Write:** one conditional create under the same name-derived id as a film created by Attach as trailer
  (`EpisodeTrailerAttachService.NewFilmId`). Overlapping creates converge on one document, and the loser is a **409**
  naming the winner. If the film under that id has been renamed since, the **409** names it under its current name; if
  it was deleted, the **409** carries no film and asks the caller to send again (same wording and classifier as Attach as
  trailer, `FilmCreateRace`).
- **Search:** the film document is pushed after the create. If the push fails the film is kept and the response is a
  **500** with `failureIndexing: true` and the `filmId`. A film save, the Indexer's scheduled film push or
  FilmSearchPusher then indexes it.
- **Re-sending** the same identity is safe: it is the 409 above (identity or name clash) with the existing film's id,
  and nothing is written.

## Response (CQRS)

A command returns an acknowledgement, not the film: **202** `{ filmId, name }`. The client GETs `film/{filmId}` for
`tmdbId`, `imdbId`, `release` and the rest. Other outcomes:

| Status | Body |
| --- | --- |
| 200 | `identityDecision` candidates, or `cancelled: true`. Nothing written |
| 400 | `error` (no ids or title, bad id, ids for different films, name with `/`, an IMDb-only id that is not a film) |
| 404 | `error` (no TMDB movie for the id and, for an IMDb id alone, no IMDb title either; or no identity found for a title without `continue`) |
| 409 | `filmId`, `name`, `error` of the existing film (no `filmId` when the winner was deleted: send again); or, for a name that is a live `film/{name}` redirect, `error` + `redirectKey` + `redirectTarget` (no `filmId`), or `error` + `retryable: true` when the redirect store could not be read (#1791) |
| 503 | `error`, `retryable: true`: TMDB could not be read for an IMDb id sent alone. Nothing written |
| 500 | `failureIndexing`, `filmId`, `name` when the search push failed |

## Title lookup from an id (#2121)

`POST catalogue/identity/lookup` (`curate`, writes nothing) takes `{ "kind": "Film", "imdbId" }` or
`{ "kind": "Film", "tmdbId" }` with no `title`, for the New film dialog. It answers `Matched` with `title` and `ids`
(`imdbId`, `tmdbId`, `release`), or `NoMatch` with a `message`. An IMDb id TMDB does not have takes its title from
IMDb under the same film-type rule as creating a film. A failed TMDB read is **503** `retryable: true`, never
`NoMatch`. Both ids, or a malformed id, are **400**.

## Companions (not in this PR)

- Api Worker: proxy route and OpenAPI entry, following the move-to-film and trailer-attach routes.
- Website: a curator "New film from TMDB/IMDb" action using the identity lookup and candidate picker from the move
  dialog, then "Attach trailer" from a podcast episode.
- Submit flow: check that a new film's trailer URLs count as already in the catalogue once a trailer is attached.

Tests: `FilmCreateServiceRules`, `PostFilmCreateHandlerRules`, and the trailer attach to an identity-created film in
`EpisodeTrailerAttachServiceRules` (`FunctionHost.Tests`).
