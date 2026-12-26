# TV show watch links (#1895)

A TV show can hold watch links for the whole programme (its Netflix or HBO Max title page) in `TvShow.services`, the same shape as `Film.services`. They are not copied to episodes and are not in search.

## Editing

`PATCH tvshow/{id}` with `services` (`curate`), a per-key patch: a blank `url` and `image` removes the key; a URL must be absolute http(s); the key is resolved from the URL. A URL on a host no streaming service recognises is accepted under the key the client sent (as for films), so a key does not prove where its link goes. The website names a service on a button only when the link's host belongs to that service.

`GET tvshow/{identifier}` (curator) returns `services`.

## Public display

The links are **not public yet**. `/tv/{name}` is anonymous and reads search, which has no show document. Public film and TV metadata comes from search, not from R2 (Jon), so showing these links waits for D1 search. Nothing publishes them: the R2 object `tvshow-links`, its publisher and the `PublishR2 tvshow-links` verb added with #1895 have been removed.

## Keeping the links

- Merging shows (`MergeTvShows`) adopts the source show's links under keys the target lacks.
- A resumed podcast to TV show kind transfer keeps the stored show's links.
- Moving a TV show to a news show is refused (409) while it has links, because a news show cannot hold them.
