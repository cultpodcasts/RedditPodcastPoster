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

## Curator API

| Kind | GET | PATCH |
|------|-----|--------|
| Podcast | `PodcastDto.indexRemoved` | `PodcastChangeRequest.indexRemoved` (false clears) |
| TV / News / Film | `PublisherFieldsDto.indexRemoved` | `PublisherFieldsChangeRequest.indexRemoved` (false clears) |

## Not this flag

- **Former Unlisted / `parentUnlisted`** — retired. Use `Removed` for public exclusion; use `IndexRemoved` only when a removed parent must keep hourly indexing.
- **`IgnoreAllEpisodes`** — ingest as ignored; different semantics.
- Website robots / sitemap — not covered here.
