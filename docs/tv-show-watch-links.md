# TV show watch links (#1895)

A TV show can hold watch links for the whole programme (its Netflix or HBO Max title page) in `TvShow.services`, the same shape as `Film.services`. They are not copied to episodes and are not in search.

## Editing

`PATCH tvshow/{id}` with `services` (`curate`), a per-key patch: a blank `url` and `image` removes the key; a URL must be absolute http(s); the key is resolved from the URL. A URL on a host no streaming service recognises is accepted under the key the client sent (as for films), so a key does not prove where its link goes. The website names a service on a button only when the link's host belongs to that service.

`GET tvshow/{identifier}` (curator) returns `services`.

## Public page

`/tv/{name}` is anonymous, so the links are published to R2 key `tvshow-links` (setting `content:TvShowLinksKey`, default `tvshow-links`) and served by the Api Worker at `GET /tvshow-links`:

```json
{ "shows": [ { "name": "...", "urls": { "netflix": "https://..." } } ] }
```

Only shows that are not removed and have at least one http(s) link are listed. The route is not edge-cached, so no purge is needed.

It is written by:

- a TV show PATCH that sends `services`, or changes `removed` on a show with links;
- a TV show rename, when the show has links;
- `PublishR2 tvshow-links` (also part of `lookups` and `all`);
- the weekly `SearchSuggestionsPublish` timer (Sunday 07:07 UTC), as a backstop.

A failed upload is logged and does not fail the curator's edit.

`MergeTvShows` does **not** publish. After `--apply`, run `PublishR2 tvshow-links`.

## Keeping the links

- Merging shows (`MergeTvShows`) adopts the source show's links under keys the target lacks.
- A resumed podcast to TV show kind transfer keeps the stored show's links.
- Moving a TV show to a news show is refused (409) while it has links, because a news show cannot hold them.
