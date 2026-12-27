# Weekly hubs-only sitemap (#1771, part of #1414)

RPP publishes the sitemap as files in the R2 `content` bucket once a week. **The website serves them** (slice S5, cultpodcasts/website#769: an R2 binding on the Pages project, `/sitemap.xml` and `/sitemap-hubs-{n}.xml` routed to a handler, with the static `sitemap.xml` asset as the fallback while the R2 object does not exist). Nothing in this repo serves HTTP for the sitemap and nothing here writes production from an agent session.

**Serving (website#769, shipped):** the website reads these R2 objects and serves `/sitemap.xml` and `/sitemap-hubs-{n}.xml`, so what a publish writes is live from that publish. See `cultpodcasts/docs/sitemap.md` in the website repo.

**Cache TTL:** the publisher sets no `Cache-Control` on the objects (no other `ContentPublisher` put does either), so the website/Pages layer owns the TTL it serves them with.

## Before first run (checklist)

- [ ] Jon confirms the R2 API token behind `cloudflare:R2AccessKey` / `R2SecretKey` allows `ListObjectsV2` and `DeleteObject` on the `content` bucket. Every other publisher only does `PutObject`; this one also lists the prefix (for ETags) and deletes stale chunks. Without that scope the first Sunday run throws (telemetry `Success=false`) and nothing is lost. No token is changed from an agent session.

## What is listed (hubs only, Jon 13 Dec 2026)

| Hub | URL | `lastmod` |
| --- | --- | --- |
| Podcast | `/podcast/{name}` | podcast `latestReleased` |

Rules (all pinned by `SitemapBuilderRules` / `SitemapPublisherRules`):

- **No item pages** (no `/podcast/{name}/{id}`), and **no TV show, film, news or subject hubs**. The sitemap lists no TV show, film or news hubs (`homepage` / `homepage-ssr` still carry news reports, TV episodes and films, and `search-suggestions` still carries TV show, news organisation and film names): a TV, film or news page is found through D1 search ([#2013](https://github.com/cultpodcasts/RedditPodcastPoster/issues/2013)). News organisation and news show hubs, listed until then, drop out at the next weekly publish.
- **What stays outside search** (Jon, 24 Dec 2026): the homepage, search suggestions, rename redirects and the public database export stay as they are. Only `GET /public/episode/{id}` moves to D1, after the search switch ([#2096](https://github.com/cultpodcasts/RedditPodcastPoster/issues/2096)). `SearchOnlyMetadataRules` fails if another content publisher starts reading TV, film or news repositories.
- **The rule for new work** (Jon, 25 Dec 2026, [#2073](https://github.com/cultpodcasts/RedditPodcastPoster/issues/2073)):
  > Film, TV show and news details, links included, reach public pages through search. If search does not have them yet, the feature waits. Do not build another file or web address for them. What already exists stays.
- A podcast that is `Removed`, has a blank name or has no `latestReleased` is not listed.
- Names are display names, percent-encoded like the site's `encodeURIComponent` (`CatalogueShortId.PodcastHubPath`, the same encoder as every other site link), then XML-escaped by `XmlWriter` (`&` becomes `&amp;`).
- `lastmod` is the podcast's latest release as a UTC **date** (`yyyy-MM-dd`), never the generation time. It is omitted when unknown.
- URLs are deduplicated and ordered ordinally by `loc`, so an unchanged catalogue produces byte-identical files.
- At most 10,000 URLs per chunk (sitemaps.org allows 50,000 URLs and 50 MB uncompressed per file).
- The publisher throws, writing nothing, when there are zero hubs (a failed read must not wipe the live sitemap).

## R2 keys (bucket `content`, prefix `content:SitemapKeyPrefix`, default `sitemap`)

| Key | Content | Public URL (built on `content:SitemapSiteOrigin`) |
| --- | --- | --- |
| `sitemap/sitemap.xml` | `<sitemapindex>` listing every current chunk, written last | `https://cultpodcasts.com/sitemap.xml` |
| `sitemap/sitemap-hubs-{n}.xml` | `<urlset>` of up to 10,000 hubs, `n` from 1 | `https://cultpodcasts.com/sitemap-hubs-{n}.xml` |

Write order: chunks first, index last, then stale chunks deleted. A file whose MD5 equals the R2 ETag already under the key (one `ListObjectsV2` per run) is not rewritten. Stale deletion only removes keys under `{prefix}/` named `sitemap-hubs-{n}.xml` that are no longer produced; nothing else in the bucket is touched, and a blank prefix is refused.

## Schedule

`Cloud/Indexer/Triggers/SitemapPublishTrigger.cs`, `SitemapPublish`, NCRONTAB `0 37 7 * * 0` (Sunday 07:37 UTC), 30 minutes after `SearchSuggestionsPublish` (`0 7 7 * * 0`, Sunday 07:07). Other Indexer timers: `D1SearchReconcile` `0 30 4 * * 0`. Failures throw, so AppRequests records `Success=false`. No `PublishR2` target and no Api cache purge (the website serves the files with its own TTL).

## Settings

| Setting | Default | Purpose |
| --- | --- | --- |
| `content:SitemapKeyPrefix` | `sitemap` | R2 folder for the files; scopes stale deletion; must not be blank |
| `content:SitemapSiteOrigin` | `https://cultpodcasts.com` | Absolute origin of every `loc` |

Both have defaults (every other `ContentOptions` member is `required`, so a new required member would stop every host that binds `content` at startup). They are set explicitly in `Infrastructure/functions.bicep` (`content` app settings) and `Console-Apps/Discover/appsettings.json`.
