# Unlisted / internal-only series (#1606)

A podcast marked **unlisted** stays fully indexed in Cosmos (curator API, discovery ownership, Index) but must **never** appear on public surfaces.

## Flag

| Field | Where |
|-------|--------|
| `Podcast.Unlisted` (`unlisted` bool?, omit when null/false) | Parent document |
| `Episode.ParentUnlisted` (`parentUnlisted`) | Denormalised on episodes for Azure Search pull SQL and homepage counts |

Curator PATCH/GET: `PodcastChangeRequest.unlisted` / `PodcastDto.unlisted`. **False clears** to null (same omit-when-false pattern as `ignoreAllEpisodes`).

`Podcast.IsUnlisted()` is the C# check. TV show / news organisation flags are a follow-up.

## Public exclusions

| Surface | Behaviour |
|---------|-----------|
| Azure Search push (`EpisodeSearchIndexEligibility`) | Exclude when parent is unlisted |
| Azure Search pull (`CreateSearchIndex` `ActiveEpisodesFilter`) | Require `parentUnlisted` absent/null/false |
| Flip to unlisted (podcast PATCH) | Hydrate `ParentUnlisted` on episodes; **delete** existing search docs for that podcast. Shortener delete stays **Removed-only** (unlisted series remain in the shortener). |
| Clear unlisted (podcast PATCH `unlisted: false`) | Hydrate `ParentUnlisted` to null on episodes; does **not** call `IndexEpisodes` — same as un-remove: Azure Search pull re-ingests from Cosmos `_ts` / change detection. |
| D1 search mirror | Same eligibility as Azure (Removed-style) |
| Homepage / hero auto-promote | Skip unlisted parents / `HeroAutoPromoteSkipReason.Unlisted` (`PublisherCosmosFilters.ReleasedOnOrAfterListed`) |
| Social (X / Bluesky / Reddit candidates) | Skip like Removed (same listed filter for candidate load) |
| Search suggestions builder | Omit unlisted podcasts |

## Not this flag

- **`Removed`** — gone from public *and* treated as deleted for most pipelines.
- **`IgnoreAllEpisodes`** — ingest as ignored; different semantics.
- Website `robots.txt` / sitemap / `noindex` — companion (website repo or follow-up issue).

## Multi-channel (MMS)

News orgs already support `additionalYouTubeChannels` (#1370). Podcasts do **not** in this slice. Attaching multiple YouTube channels under one unlisted podcast is a separate follow-up; do not block the unlisted flag on it.
