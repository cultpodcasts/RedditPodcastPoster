# ADR 0008: A news organisation owns podcasts, as a NewsPodcast entity

- **Status:** Proposed, revised 22 Dec 2026, awaiting Jon's approval (design only; nothing implemented, nothing written to production)
- **Date:** 2026-12-21; revised 2026-12-22 (#1986)
- **Related:** #1672 (this design), #1986 (this revision), #1616 (NewsShow epic), #1652 (nested NewsShow routes), #1414 (NewsShow rename and redirect), #1761 (TvShow-owned-by-org removed), #1665 (kind-transfer job), #1898 (post state goes with the item), #1370 / #1615 (additional YouTube channels), #1765 (backup catalogue), [ADR 0002](0002-separate-catalogue-content-containers.md), [ADR 0003](0003-unified-playable-search-document.md)

## Superseded: M1 (nullable `Podcast.NewsOrganisationId`)

The first version of this ADR (21 Dec 2026) recommended **M1**: a nullable `NewsOrganisationId` and `NewsOrganisationName` on `Podcast`, no new container, episodes untouched. **That model is withdrawn.** Jon's direction, 22 Dec 2026 (side chat): "it makes sense to have a news-podcast as news-show is a tv-show belonging to a news-org" and "there can be inheritance and/or interface shared by concrete types. new entity, new container". Decision D1 is now: a new first-class **NewsPodcast** entity in its own Cosmos container, owned by a `NewsOrganisation`, parallel to `NewsShow`. It is not a nullable parent link on `Podcast` and it is not a `NewsShow` conversion. The routes, redirect and short-link mechanics from the first version carry over (adapted below), because the reader side does not care how the owner is stored.

## Context

Some outlets run a news desk and podcasts under one brand. In The News, Telegraph and Belfast Telegraph are standalone `/podcast/{name}` parents today (ticket text; the production state of those three is **unverified**, no production read was made). Curators want them under the news organisation: a hub section, search parentage and an admin attach/detach without scripts.

Rulings that bind this design:

- 12 Dec 2026: a TV show is **never** parented by a news organisation; a show that belongs to one is a NewsShow (#1616, #1761). The facet-model link to #1414 is withdrawn.
- 16 Dec 2026: Jon chose option B (nested routes with 301s), design only.
- 19 Dec 2026, Jon's direction: (1) a news-organisation-owned podcast uses the same slot as a news show: hub `/news/{org}/{name}`, episodes `/news/{org}/{name}/{id}`; (2) the design may define routes across the whole site; (3) it MUST state how old links redirect, especially short links and tweets already posted: **short links are re-pointed** (settled), items move, posted state stays with the item (#1898); (4) the same name for a podcast and a news show in one organisation is fine (no uniqueness rule), search queries both types and results state their type; the design proposes what a typed URL opens when both exist.
- 22 Dec 2026, Jon's direction: the NewsPodcast entity and container above, with a base class and/or interface shared by the concrete catalogue types.

## What exists today (code read on `origin/main`, 22 Dec 2026)

| Fact | Where |
|------|-------|
| `Publisher` is the abstract base (`CosmosSelector`, `IPublicEntity`): `FileKey`, `Name`, `Description`, `LatestReleased`, `Language`, `LastIndexed`, `Removed`, `IndexRemoved`, `PublisherName`, social handles, hashtags, subject defaults, `SearchTerms`, `KnownTerms`. `Podcast`, `TvShow`, `NewsOrganisation`, `NewsShow` and `Film` all derive from it. | `Class-Libraries/RedditPodcastPoster.Models/Catalogue/Publisher.cs`, `.../Podcasts/Podcast.cs`, `.../TvShows/TvShow.cs`, `.../News/NewsOrganisation.cs`, `.../News/NewsShow.cs`, `.../Films/Film.cs` |
| `Podcast` is the only non-sealed concrete type. It holds the podcast-pipeline fields (Spotify / Apple / YouTube ids, `AdditionalYouTubeChannels`, playlist and expensive-query flags, regexes, release authority, `PrimaryPostService`, `MinimumDuration`, ...) directly and is its own `IYouTubeIndexingSettings`. `TvShow`, `NewsOrganisation` and `NewsShow` implement `IHasYouTubeIndexingSettings` and keep the same settings in a `CatalogueIndexingSource` `indexing` block (the indexer builds a transient `Podcast` from it). | `.../Podcasts/Podcast.cs`, `.../Podcasts/IYouTubeIndexingSettings.cs`, `.../Catalogue/CatalogueIndexingSource.cs` |
| `NewsShow` is `[CosmosSelector(ModelType.NewsShow)]` (ModelType 37), requires `NewsOrganisationId`, carries denormalised `NewsOrganisationName`, `indexing` and `AdditionalYouTubeChannels`. Its playables are `NewsReport`s that carry the same `NewsOrganisationId`. There is no shared interface for "owned by a news organisation" today. | `.../News/NewsShow.cs`, `.../News/NewsReport.cs`, `.../Cosmos/ModelType.cs` |
| Cosmos containers are explicit per type: `NewsShows` has partition `/id`, `NewsReports` has `/newsOrganisationId`, `Episodes` has `/podcastId`. A new container needs a `CosmosDbSettings` property, a `ICosmosDbContainerFactory.Create...Container()` method, a repository and DI registration. | `Infrastructure/cosmos-db.bicep`, `Infrastructure/functions.bicep` (`cosmosdb__NewsShowsContainer`), `Class-Libraries/RedditPodcastPoster.Persistence/Configuration/CosmosDbSettings.cs`, `.../Factories/CosmosDbContainerFactory.cs`, `.../Extensions/ServiceCollectionExtensions.cs`, `.../Repositories/NewsShowRepository.cs` |
| Backups: `CosmosContainerBackupCatalogue` lists every `*Container` setting as `Downloadable` or `Excluded` with a reason; a business-rules test fails the build when a new container is in neither (#1765). `NewsShowsContainer` is downloadable. | `Console-Apps/CosmosDbDownloader/CosmosContainerBackupCatalogue.cs` |
| `PublicDatabasePublisher` builds the public catalogue from podcasts, TV shows, organisations, news shows and films (`PublicKind`: Podcast, TvShow, NewsOrganisation, NewsShow, Film). `PublishR2` is a separate console app; **how it consumes the public database for a new kind is unverified**. | `Console-Apps/CultPodcasts.DatabasePublisher/PublicDatabasePublisher.cs`, `.../Consistency/PublicKind.cs`, `Console-Apps/PublishR2/` |
| 88 non-test files take `IPodcastRepository`; the podcast pipeline (index, enrich, Spotify / Apple lookup, submit, posting) is written against `Podcast` and the `PodcastEpisode` pair. | `rg IPodcastRepository` over `Class-Libraries`, `Cloud`, `Console-Apps` |
| Podcast kind transfer targets are only `TvShow` or `NewsOrganisation` and **convert** the podcast (episodes become TV episodes or news reports); `NewsShow` is never a direct transfer target. | `Class-Libraries/RedditPodcastPoster.Models/Catalogue/CatalogueParentKind.cs`, `Cloud/Api/Services/Podcasts/PodcastKindTransferService.cs` |
| `PostStateCarry.Carry(source, target)` raises (never lowers) posted / tweeted / Bluesky flags and fills post ids on a target; every route that deletes a source episode row and keeps the item must call it (#1898). | `.../Catalogue/PostStateCarry.cs`, `docs/youtube-alternates.md` |
| The shortener key is the episode id (base64) and is never overwritten by `Write`; `Redirect(podcastEpisode, sitePath)` repoints one key at a root-relative site path (used by the film move). | `Class-Libraries/RedditPodcastPoster.UrlShortening/Services/ShortnerService.cs`, `ShortnerEpisodePath.cs`, `Cloud/Api/Services/Episodes/EpisodeFilmMoveService.cs` |
| Short ids: podcast episodes are the unprefixed 16-byte GUID base64url; Film / TV / News prepend `f` / `t` / `n`; `TryDecode` returns kind null (= Episode) for the unprefixed form. | `Class-Libraries/RedditPodcastPoster.UrlShortening/Extensions/CatalogueShortId.cs` |
| KV redirects: podcast keys are the bare old name; `news/`, `tv/`, `film/`, `newsshow/` keys carry a prefix; a TV-to-NewsShow move writes `tv/{old}` with value `news/{org}/{show}` and repoints earlier renames (#1770, #1774); a key cannot be a redirect source twice; the bulk write is bounded by the KV 10,000-pair cap. | `Class-Libraries/RedditPodcastPoster.CloudflareRedirect/Models/CatalogueRedirect.cs`, `docs/news-show-rename.md` |
| Search records carry `contentKind`, `seriesName`, `podcastName`, `newsShowId`, `newsShowName`; there is no organisation field on a podcast-episode record. D1 mirrors `contentKind`, `seriesName`, `newsShowId`, `newsShowName`. | `Class-Libraries/RedditPodcastPoster.Search/Models/EpisodeSearchRecord.cs`, `.../EntitySearchIndexer/D1Search/D1SearchDocument.cs`, `.../EntitySearchIndexer/Extensions/CataloguePlayableSearchDocument.cs` |
| Website `kv-redirect.ts`: the `/podcast/` branch builds `/podcast/` + the **bare** value, so a value `news/{org}/{name}` would become `/podcast/news/...`; `movedToNews` is used only for `tv/` keys; `/news/{org}[/rest]` reads `news/{org}` and, for a non-id second segment, `newsshow/{show}`; `usableRename` rejects any value containing `/`. Api Worker: a 2-segment news path whose second segment is a UUID or catalogue short id is an item, otherwise a hub; a news hub name is always an organisation. (Read on the default branch via `gh api` on 21 Dec; not re-read for this revision.) | website `cultpodcasts/src/app/kv-redirect.ts`; Api `src/hubPageDetails.ts`, `workers/search/migrations/` |

**Still unverified:** how the Worker resolves a shortener value into a page; website route resolution and org hub UI beyond `kv-redirect.ts`; the production existence, ids and episode counts of the three podcasts and their organisations; the live shortener and KV contents; whether podcast names are unique across organisations; how `PublishR2` consumes the public database; whether a Cosmos container swap of a parent row reaches the D1 drip. Each slice below that depends on one starts with a read-only check.

## Decision

### 1. Shared base and interface

What the concrete types already share is `Publisher`. Proposed minimal contract, no field moves and no renames:

- **Keep `Publisher` as the shared base.** NewsPodcast derives from it through `Podcast` (below), so it is a `Publisher` like the rest.
- **`NewsPodcast : Podcast`, sealed, own `ModelType` (45), `[CosmosSelector(ModelType.NewsPodcast)]`.** It reuses every podcast-pipeline field and the whole podcast pipeline (index, enrich, Spotify / Apple / YouTube lookup, posting) unchanged, because those take a `Podcast`. It adds exactly two members, `NewsOrganisationId` (required Guid) and `NewsOrganisationName` (denormalised), the same names and JSON (`newsOrganisationId` order 3, `newsOrganisationName` order 90) as `NewsShow`. It never holds a `CatalogueIndexingSource` `indexing` block (the podcast fields are its own settings, like `Podcast`).
  - Alternative considered: an intermediate `abstract class PodcastParent : Publisher` with `Podcast` and `NewsPodcast` as siblings. It is cleaner but moves ~40 members out of `Podcast` and touches the 88 `IPodcastRepository` consumers in one change. Not recommended; `Podcast` is already non-sealed, so subclassing is the smaller step. Decision 2 for Jon.
- **One new interface `INewsOrganisationChild`** (`Guid NewsOrganisationId`, `string? NewsOrganisationName`), implemented by `NewsShow` and `NewsPodcast`. It is what the organisation hub, the organisation-rename cascade and the `HasChildren` delete guard talk to, so the cascade code is written once. `NewsReport` stays as it is (it carries the id but is a playable, not a parent).
- **`IHasYouTubeIndexingSettings` unchanged:** `NewsPodcast` is a `Podcast`, so `YouTubeIndexing` returns itself, and `CatalogueParentYouTubeChannels.Of(parent)` and the channel-ownership and uniqueness checks gain one arm (main and additional channels of a NewsPodcast, same as a podcast).
- **What stays separate:** `TvShow` (own container, TV episodes, never news-parented), `NewsShow` (video news programme, `NewsReport` playables), `NewsOrganisation`, `Film`. NewsPodcast is not a NewsShow, not a TvShow, and not a nullable link on `Podcast`.
- **`CatalogueParentKind`** gains `NewsPodcast` as a submit / routing / transfer target (JSON name `NewsPodcast`; no integer values), alongside the existing `TvShow`, `NewsOrganisation`, `NewsShow`. A kind transfer to it needs an organisation (see section 4).

Risk stated plainly: `IPodcastRepository` is `Podcasts`-only. With NewsPodcast in its own container, every place that resolves a parent by `podcastId` (submit, enrich, indexing, posting, episode get, public pages) must find a NewsPodcast too. The recommendation is a **composite read path** behind the existing abstraction (`IPodcastRepository.GetPodcast(id)` reads `Podcasts` then `NewsPodcasts`; `GetAll` unions, `Save` routes by runtime type) so the 88 consumers do not change. The cost is that the Podcast-only queries (by name, by file key, by channel id, all-ids for the indexer) each need a second container read; this is the main implementation risk and slice S2 isolates it. Whether any consumer binds to the concrete `PodcastRepository` or the `Podcasts` container directly is unverified and is the first check in S2.

### 2. The new container

Follows the AGENTS.md container conventions and mirrors `NewsShows`:

| Item | Decision |
|------|----------|
| Cosmos container name | `NewsPodcasts` (setting `cosmosdb:NewsPodcastsContainer`, default `NewsPodcasts`; env `cosmosdb__NewsPodcastsContainer` in `Infrastructure/functions.bicep` beside `cosmosdb__NewsShowsContainer`) |
| Partition key | `/id` (hash), as `Podcasts`, `TvShows`, `NewsShows` |
| Bicep | A `newsPodcastsContainer` resource in `Infrastructure/cosmos-db.bicep` after `newsShowsContainer`, same shape, no `defaultTtl`, no unique key; applied only through the Actions provision run (see the provision latch in AGENTS.md; no local deploy) |
| TTL | **None.** Durable catalogue data, like `NewsShows`. |
| Code | `CosmosDbSettings.NewsPodcastsContainer`, `ICosmosDbContainerFactory.CreateNewsPodcastsContainer()`, `CosmosDbSettingsValidator` entry, `NewsPodcastRepository` (read, save with `IFileKeyClaimStore.Acknowledge`, patch, delete), registered beside `NewsShowRepository` |
| `CosmosContainerBackupCatalogue` | **Downloadable**: `["NewsPodcastsContainer"] = DownloadContainerSelection.NewsPodcastsName`, plus the `DownloadContainerSelection` name. Durable parent data must be in every backup; the business-rules test enforces it. |
| DatabasePublisher | Included. `PublicKind` gains `NewsPodcast`; `PublicDatabasePublisher` loads the new repository and publishes each live NewsPodcast with the same consistency and baseline-release rules as a podcast. **Publishing shape** (a public `NewsPodcast` document or a Podcast document carrying `newsOrganisation`) is a slice decision; the website reads the public record. |
| PublishR2 | Treated as a consumer of the public database; how it picks up a new kind is unverified and is a read-only check in S4. |
| Search | Included: NewsPodcast episodes are `Episode` documents (section 3) and the new organisation fields on the D1 document describe their parent. The Azure AI Search data source reads `Episodes`, which does not change, so no new Azure data source is needed (the Free tier's three are full) and Azure is untouched. |
| File keys | `FileKeyClaims` is shared across catalogue types; the NewsPodcast keeps its existing file key (a transfer carries it) and `Acknowledge` is called on save as for `NewsShow`. Committed claims are permanent (ADR 0005); never purged. |

### 3. Episodes stay podcast-style `Episode`s (recommended: yes)

NewsPodcast episodes remain `Episode` rows in the existing `Episodes` container (partition `/podcastId`), keyed by the NewsPodcast's id. They are not `NewsReport`s and not a new episode container.

Why:

- The content is audio-first podcasts with Spotify, Apple and YouTube ids. `Episode` already models those ids and the podcast pipeline (lookups, enrichment, the `EpisodeLookup` clearing-house) is written against it. A `NewsReport` has none of them (it is a news playable with a URL), so a conversion is lossy (the first version of this ADR rejected M3 for the same reason).
- `Episode.Language` null = English is unchanged (AGENTS.md; `EpisodeLanguageResolution`). No read-time coalescing to the parent's language; a parent default-language change still goes through `ApplyPodcastDefaultLanguageChange(previous, new)`.
- Posting eligibility stays the **podcast** rule: a podcast episode is postable to X / Bluesky only with a YouTube or Spotify URL (YouTube only for a YouTube release-authority parent). NewsPodcast must use the `IPodcastEpisodeFilter` podcast path, never the `...CataloguePlayables` methods (the two must not be conflated, AGENTS.md; `docs/catalogue-social-posting.md`). A test states it.
- Episode ids are globally unique and short ids are the unprefixed form, so the short-link and redirect machinery is unchanged.
- Search `contentKind` stays `Episode` (no new kind), and the Azure `Episodes` data source keeps working.
- `podcast.Removed` stays the removal flag; the same rule holds for `NewsPodcast.Removed`.

The cost is the dual-container parent lookup in section 1; it is accepted to avoid an episode migration.

### 4. Kind transfer to NewsPodcast is a data move

Podcast to NewsPodcast is a move of the parent row between containers. The existing `ParentKindTransferJobs` machinery (#1665) and its single-flight lock are reused for status; the transfer is a **new target on the kind-transfer service** (`CatalogueParentKind.NewsPodcast`) that **requires** a `newsOrganisationId` (the existing transfer cannot supply one for a NewsShow, which is why that target is excluded; a NewsPodcast target takes the id in the request).

**Recommended: the NewsPodcast keeps the podcast's `Id` (Guid) and `FileKey`.** Consequences:

- **No episode row moves, none is deleted, so no post state is lost.** Episodes stay in `Episodes` under the same `podcastId`; posted / tweeted / Bluesky flags and ids are untouched. `PostStateCarry.Carry` is not reached on this path; a test states "a transfer never changes an episode's post state or id". If Jon instead wants a new id (Decision 4), every episode row is re-created under the new `podcastId` (partition change, so a delete and create) and `PostStateCarry.Carry` runs in the same write for each (#1898); that is a much larger, riskier move and is not recommended.
- Short-link keys (episode GUIDs) and episode ids never change.
- A `Podcast` id held in the shortener's default value `{podcastSafeName}/{episodeId}` still resolves through the redirect below.

Procedure, **one podcast at a time**, dry run first, **Jon's OK per batch** (as #1646):

1. **Read-only preflight (no writes):** podcast id, name, file key, episode count, KV redirect keys (by name and as a value), shortener sample values, the target organisation (id, name, removed, same-named NewsShow), name that decodes as a short id, existing redirect source for `news/{org}/{name}`, `removed`.
2. **Backup first:** a verified CosmosDbDownloader backup of `Podcasts`, `Episodes`, `NewsOrganisations`, plus the KV namespace listing and the shortener keys of the podcast's episodes. Do not modify backup files.
3. **Copy, verify, then retire:** write the `NewsPodcast` row (same id, file key, all podcast fields, plus `newsOrganisationId` / `newsOrganisationName`) with `NewsPodcastRepository.Save`; read it back and compare; only then mark the old `Podcasts` row `removed` (it is **not hard-deleted** in this ticket; hard delete is a later, separately approved step after the soak). While both rows exist, the composite read prefers `NewsPodcasts` for an id found in both, and the indexer excludes the `removed` podcast row.
4. **Redirects and short links** (section 6): write the KV redirect, repoint earlier renames, repoint each episode's short link at the nested path. Resumable and idempotent.
5. **Verify:** old hub and one old episode 301 once; one short link in one hop; org hub Podcasts strip; sitemap entry; D1 document org fields; no episode id or short id changed; the hourly indexer still runs the podcast.
6. **Rollback:** reverse the redirect, restore short-link values (`Restore`), re-activate the `Podcasts` row (clear `removed`), delete the `NewsPodcast` row. Nothing is destroyed until the later hard-delete step; before that step the backup also holds the old rows.

### 5. Routes (unchanged from Jon's 19 Dec direction) and the same-name chooser

| Page | Path |
|------|------|
| Org hub | `/news/{org}` (lists reports, shows and podcasts) |
| NewsPodcast hub | `/news/{org}/{name}` |
| NewsPodcast episode | `/news/{org}/{name}/{shortId}` with the **unprefixed** podcast short id |
| Show hub / show report | `/news/{org}/{show}` and `/news/{org}/{show}/{n-id}` (unchanged) |
| Desk report | `/news/{org}/{n-id}` (unchanged) |
| Standalone podcast | `/podcast/{name}[/{shortId}]` (unchanged) |

- The kind lives in the short id (an unprefixed id is an Episode, `n` a news report), so episode URLs are never ambiguous. The existing 2-segment rule (#1652: a second segment that parses as a catalogue short id or GUID is a desk item, otherwise a hub) stays; a name that decodes as a short id (22 or 23 base64url characters) is refused at the transfer (a clear 400), not guessed.
- `CatalogueShortId` gains one builder for the nested NewsPodcast hub and episode paths (as `NewsShowHubPath` / `NewsShowReportPath`), so website, Worker and RPP agree. X and Bluesky posts keep using the shortener for podcast episodes.
- **The same-name chooser simplifies.** With NewsPodcast as its own type, hub resolution is two typed lookups, `NewsShows` by (org, name) and `NewsPodcasts` by (org, name), instead of a Podcast query filtered by an optional organisation. The result already states its type, so no per-podcast "has an organisation" test exists. Recommendation stays **P1 chooser**: both exist, a small page lists "Show" and "Podcast" with their own links; the canonical link emitted by search and the sitemap is `/news/{org}/{name}?type=show` or `?type=podcast`, only for a name that exists in both. P2 (show wins) and P3 (podcast wins) are simpler but make one of them unreachable by its bare link. A same-name pair is allowed and reported (`nameSharedWithNewsShow: true` in the transfer outcome). News **show** names stay globally unique (`docs/news-show-rename.md`).
- Whole-site: search results, the shortener, the sitemap, page-details responses and "Part of {org}" take the canonical nested path; the flat path always 301s.

### 6. Old links, short links and tweets

Principle: **no old URL and no posted link stops working; nothing is deleted** (the old row is only deactivated, section 4).

1. **KV redirects.** The transfer writes one redirect for the hub: key = the bare podcast name (existing podcast redirect key space), value `news/{org}/{name}`. A podcast name cannot contain `/`, so the value is unambiguous against today's bare values. The website's `/podcast/` branch of `renamedSeriesRedirect` is extended (not `movedToNews`): a value of the form `news/{org}/{name}` sends `/podcast/{name}` to `/news/{org}/{name}` and `/podcast/{name}/{id}` to `/news/{org}/{name}/{id}` with the **same unprefixed short id**, query kept. A new `CatalogueRedirectKind` builds it, with the loop guard (refused when `news/{org}/{name}` is already a redirect source).
2. **Earlier renames are repointed in the same step** (the `RepointTvRedirects` shape, #1774): every key whose bare value is the old name is repointed to the nested value in one KV pass, so `/podcast/A`, `/podcast/A/{id}`, `/podcast/B`, `/podcast/B/{id}` are all one hop. Inherited limits: the KV `GetAll` page limit and the 10,000-pair bulk cap.
3. **Short links (what tweets and posts carry).** The key is the episode GUID in base64 and never changes, so every posted short link keeps resolving. The transfer repoints each episode's key at `/news/{org}/{name}/{shortId}` via the existing `Redirect(podcastEpisode, sitePath)` shape so a click is one hop. `IShortnerService.Redirect` writes one key per call, so a bulk, resumable, idempotent path is added (batches under the KV cap). Until a batch finishes a click still works through the redirect (two hops). Rollback restores each default value (`Restore`).
4. **Posted state.** Episodes are not moved (section 4), so state stays exactly as it is; the guard test is above. A path that re-creates rows must call `PostStateCarry.Carry` in the same write (#1898).
5. **Renames.** The stored values carry names, so they are repointed in the same pass:
   - NewsPodcast renamed (A to B in organisation O): an organisation-independent key `newspodcast/{A}` with the bare new name `B`, like `newsshow/`, read by the website for a non-id second segment alongside `newsshow/`; refused (409) when the key exists or another podcast already has the old name in any organisation (global guard, as for shows). Redirect values `news/O/A` become `news/O/B` and short-link values `/news/O/A/{id}` become `/news/O/B/{id}` (resumable batches).
   - Organisation renamed (O to P): the website already rewrites the organisation segment of a visited URL; the organisation rename also rewrites each attached NewsPodcast's redirect value `news/O/{name}` to `news/P/{name}` (one bulk write) and its short-link values in resumable batches, and cascades `NewsOrganisationName` through `INewsOrganisationChild` (a single-field patch so indexer state is not overwritten), so every old URL stays one hop.
   - Same-name hazard: the reader cannot tell a show from a podcast by URL, so create / rename refuse a podcast name that is a live `newsshow/{name}` or `newspodcast/{name}` source and a show name that is a live `newspodcast/{name}` source (as #1768 / #1787).
6. **Moving a NewsPodcast between organisations** repoints the previous nested key to the new nested value (one hop). **Transfer back to a standalone Podcast** (the rollback of section 4, or a later curator action) writes the reverse redirect `/news/{org}/{name}[/{id}]` to `/podcast/{name}[/{id}]`, loop-guarded, and restores short-link values; whether this is offered as a curator action or only as rollback is Decision 5.
7. **Sitemap.** A NewsPodcast is listed once by its nested hub URL (`docs/sitemap.md`); its `/podcast/{name}` entry is dropped (it 301s). A same-name pair lists the `?type=` forms.

### 7. Admin API surface (CQRS)

A command returns an empty 202 or a command outcome, never the resource; the client then GETs it (AGENTS.md CQRS).

- Transfer to NewsPodcast uses the existing kind-transfer enqueue (`ParentKindTransferJobs`, #1665) with target `NewsPodcast` and a required `newsOrganisationId`; status is the existing job read. Permission `curate`, as the shows list. Final route names are a slice decision.
- `GET newsorganisation/{id}/podcasts` (curate) beside `.../shows`: id, name, file key, latest released, removed (a single-partition-free query over `NewsPodcasts` by `newsOrganisationId`; the volume is small, unverified).
- Organisation delete gains `HasPodcasts` (409) beside `HasShows`, through `INewsOrganisationChild`.
- Refused (400/404/409): organisation unknown or removed; podcast removed; name that decodes as a short id; the nested key is a live redirect source.
- The generic `PATCH podcast/{podcastId}` keeps working on a NewsPodcast through the composite read path (it is a `Podcast`); `PATCH` of `newsOrganisationId` is **not** accepted there (moving between organisations is its own command with the redirect work).

### 8. Search

- `contentKind` stays `Episode`. Add nullable `newsOrganisationId` and `newsOrganisationName` to the D1 document, set only for episodes whose parent is a NewsPodcast (the "null is omitted" convention of `newsShowId`). The org page Podcasts strip and an "in {org}" filter use them.
- **Azure unchanged** (a filterable field needs an index schema update and Jon's OK). Until `searchPrimaryEngine` flips to D1, an Azure result for a transferred podcast builds the legacy `/podcast/{name}/{id}` link, which 301s. No production Worker deploy or engine flip is part of this design.
- The transfer must refresh each episode's document. The D1 drip watches episode `_ts` (`docs/search-platform/sync-and-replication.md`); a parent-container change alone may not reach it (unverified), so the slice either touches the episodes or pushes directly and tests it.

## Slices (each its own ticket with `Closes`; none filed)

Order is readers first, writers last (as #1652); deploy order within a feature is RPP, then Api, then website. Every PR carries a `BusinessRules` test whose `DisplayName` states its rule.

| Slice | Repo | Scope (one PR, ticket-sized) | Reaches RFR alone? | Depends on |
|-------|------|------------------------------|--------------------|------------|
| S1 | RPP | `NewsPodcast : Podcast` (ModelType 45), `INewsOrganisationChild` on `NewsShow` and `NewsPodcast`, `CatalogueParentKind.NewsPodcast`, serialization guard tests. **Plus** the container plumbing in the same PR so nothing is half-wired: bicep `NewsPodcasts`, `CosmosDbSettings` / factory / validator, `NewsPodcastRepository`, DI, `CosmosContainerBackupCatalogue` and `DownloadContainerSelection` entry. No behaviour change; **ships bicep, so it needs an Actions provision run before any package-only deploy (provision latch)** | yes, but must be provisioned before S2 deploys | none |
| S2 | RPP | **Composite parent read path** for `IPodcastRepository` (get by id / name / file key / channel, all ids for the indexer, save by runtime type), YouTube channel ownership and uniqueness arm, indexer and posting use the podcast path for a NewsPodcast. **Split recommended:** S2a read and index path; S2b submit / enrich / posting path, because 88 consumers make one PR too large to review. S2b needs S2a merged first (shared repository seam). | S2a yes; S2b after S2a | S1 |
| S3 | RPP | `CatalogueShortId` nested builders; redirect kinds (`news/{org}/{name}` value, `newspodcast/`) with loop and same-name guards and repoint of earlier renames; short-link bulk repoint and restore; sitemap | yes (independent of S2 up to the command wiring) | S1 |
| S4 | RPP + Api repo | DatabasePublisher `PublicKind.NewsPodcast` and public record shape; PublishR2 read-only check; D1 document org fields and the transfer refresh; D1 column and migration in the Api repo. **Split recommended:** S4a RPP (publisher + D1 document fields), S4b Api repo (D1 column), S4b first or together since the column must exist before S4a writes | S4b alone; S4a after S4b deploys | S1, Decision 7 |
| S5 | Api repo | Worker page-details and hub resolution for `/news/{org}/{name}[/{id}]` over the typed lookups, chooser data, org Podcasts strip data | yes, against fixtures | S1 contract shape only |
| S6 | website | Routes, Podcasts strip, chooser, `kv-redirect.ts` nested-podcast value and `newspodcast/` key, canonical links | yes, against fixtures | S5 contract shape only |
| S7 | RPP (Api) | Kind transfer target `NewsPodcast` with required organisation, name / redirect guards, `HasPodcasts` delete guard, `GET newsorganisation/{id}/podcasts`, organisation-rename cascade with redirect and short-link repoint, NewsPodcast rename path, contracts export | after S1, S2a, S3 merge | S1, S2a, S3 |
| S8 | website | Admin transfer UI and org-podcast list | after the S7 contract | S7 |
| S9 | RPP data | The move: preflight, backup, one podcast at a time, Jon's OK per batch, then (separately approved) hard delete of the old rows. A checklist ticket, not code | n/a | S1 to S7 deployed (provisioned), S5 and S6 deployed, Jon's OK |

Landing order: S5 and S6 (readers) can merge first, then S1, then S2a, S2b, S3, S4, then S7, S8, then S9. The first version had eight slices (S1 to S8); this model adds the container plumbing to S1, the composite read path (S2, split into S2a and S2b), and splits S4; the old S8 (the data move) is now S9.

## Decisions for Jon

1. **Approve NewsPodcast as a new entity in its own `NewsPodcasts` container** (the M1 nullable link is withdrawn), owned by a NewsOrganisation, with its episodes staying podcast-style `Episode`s in `Episodes` (language null = English, podcast posting rule unchanged).
2. **Shape:** `NewsPodcast : Podcast` (sealed) plus `INewsOrganisationChild` shared with `NewsShow` (recommended, smallest change), or an intermediate abstract base with `Podcast` and `NewsPodcast` as siblings (cleaner, much larger refactor).
3. **Composite parent read path** behind `IPodcastRepository` (recommended; the 88 consumers stay unchanged) or an explicit `INewsPodcastRepository` that every consumer adopts.
4. **Id on transfer:** the NewsPodcast keeps the podcast's id and file key (recommended; no episode moves, no post-state risk) or gets a new id (every episode re-created, `PostStateCarry` per row).
5. **Reversibility:** transfer back to a standalone podcast offered as a curator action (recommended) or kept only as the migration rollback; and moving between organisations allowed.
6. **Old row retirement:** deactivate the `Podcasts` row first and hard-delete only after a soak and your OK (recommended).
7. **Search and Azure:** D1 org fields only, Azure unchanged so Azure results link flat and 301 until the D1 flip (recommended), or approve an Azure index schema update.
8. **Same name for a podcast and a show in one organisation:** P1 chooser (recommended), P2 show wins, or P3 podcast wins.
9. **Names that decode as a short id:** refuse at transfer (recommended) or leave the existing edge.
10. **Rename key for a NewsPodcast:** organisation-independent `newspodcast/{old}` with a global clash refusal (recommended) or an organisation-qualified key.
11. **Migration of the three podcasts:** one at a time, with a backup and your OK per batch, after the readers (S5, S6) are deployed, and after an Actions provision run has created the container.

## Consequences

- A new entity, container, repository, backup entry, publisher kind and ModelType; two new D1 fields, two KV redirect shapes and a bulk short-link repoint.
- The podcast pipeline is reused by subclassing, but parent resolution becomes a two-container read; that is the main cost and risk (S2).
- A transferred podcast has two URLs for life (the nested canonical and the flat 301). The flat key is never reused: a later podcast with the same name would otherwise be hijacked, so the loop guard and the create-time refusal of live redirect sources (#1768, #1787) also cover podcast names.
- Same-name pairs add a lookup and a chooser state to hub resolution, but the typed lookups make it simpler than the M1 model.
- Nothing here changes Reddit or Twitter posting, episode language, YouTube channel ownership rules or any production data.
