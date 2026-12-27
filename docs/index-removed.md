# Removed + IndexRemoved (#1606)

A parent marked **Removed** is gone from public surfaces (search, homepage/hero, social). **IndexRemoved** is an optional companion flag: when true on a removed parent, the hourly Index pass still includes that parent so Cosmos stays fresh for curator work.

## Flags

| Field | Where | Meaning |
|-------|--------|---------|
| `Publisher.Removed` (`removed`) | Podcast / TV show / news organisation / film | Publicly gone; search push/pull and social skip as today |
| `Publisher.IndexRemoved` (`indexRemoved` bool?, omit when null/false) | Same publishers | With `removed`, hourly Index still selects the parent |

`Publisher.IsRemoved()` / `IsIndexRemoved()` are the C# checks. False on `indexRemoved` clears to null (omit-when-false), same pattern as other curator omit flags.

## Hourly Index

| Surface | Behaviour |
|---------|-----------|
| `IndexIdProvider` podcast query | Not removed (incl. null #1102) **or** `indexRemoved == true` |
| `CatalogueParentsUpdater.GetIndexableParentIds` | Same for TV + news |
| `PodcastsUpdater` / `Indexer.Index` / parent index path | Allow removed parents when `IsIndexRemoved()` |

Removed without `IndexRemoved` stays out of the hourly pass.

## New playables under IndexRemoved

When Index discovers or upserts **new** episodes / TV episodes / news reports under a parent with `IndexRemoved` (i.e. Removed + keep indexing), those playables are saved with **`Removed = true` by default** — same idea as `IgnoreAllEpisodes` marking new items ignored. Public surfaces already exclude a Removed parent; the playable flag keeps individual items removed if the parent is later un-removed without a curator review of the backlog. Existing stored playables are not bulk-flipped on Index; only newly added rows from the merge get the default.

| Surface | Behaviour |
|---------|-----------|
| `PodcastUpdater` (Update + Preview) | `AddedEpisodes` get `Removed = true` when `podcast.IsIndexRemoved()` |
| `CatalogueParentsUpdater` (TV / news) | Same on added episodes before `createPlayable` (transient podcast copies `IndexRemoved` from the parent via `ToTransientPodcast`) |

## Curator API

| Kind | GET | PATCH |
|------|-----|--------|
| Podcast | `PodcastDto.indexRemoved` | `PodcastChangeRequest.indexRemoved` (false clears) |
| TV / News / Film | `PublisherFieldsDto.indexRemoved` | `PublisherFieldsChangeRequest.indexRemoved` (false clears) |

## Not this flag

- **Former Unlisted / `parentUnlisted`** — retired. Use `Removed` for public exclusion; use `IndexRemoved` only when a removed parent must keep hourly indexing.
- **`IgnoreAllEpisodes`** — ingest as ignored; different semantics.
- Website robots / sitemap — not covered here.
