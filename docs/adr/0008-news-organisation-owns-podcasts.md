# ADR 0008: A news organisation owns podcasts, as a NewsPodcast entity

- **Status:** Proposed, revised 22 Dec 2026 (second revision, converged model), awaiting Jon's approval (design only; nothing implemented, nothing written to production)
- **Date:** 2026-12-21; revised 2026-12-22 (#1986)
- **Related:** #1672 (this design), #1986 (this revision), #1616 (NewsShow epic), #1652 (nested NewsShow routes), #1414 (NewsShow rename and redirect), #1761 (TvShow-owned-by-org removed), #1665 (kind-transfer job), #1898 (post state goes with the item), #1370 / #1615 (additional YouTube channels), #1765 (backup catalogue), [ADR 0002](0002-separate-catalogue-content-containers.md), [ADR 0003](0003-unified-playable-search-document.md)

## Options considered, and what is superseded

| Option | Shape | Outcome |
|--------|-------|---------|
| **M1.** Nullable `NewsOrganisationId` / `NewsOrganisationName` on `Podcast` | One container, no episode change | **Withdrawn** (Jon, 22 Dec). A news podcast is a distinct concrete type, as a news show is a TV show belonging to a news organisation. |
| **M3.** Convert to a `NewsShow` | Episodes become `NewsReport`s | Rejected: loses Spotify / Apple ids and the podcast pipeline; stays right for video-only programmes. |
| **N1.** New `NewsPodcast` entity and container, episodes carry a nullable `newsOrganisationId` / `newsPodcastId` / `newsPodcastName`, with `podcastId` / `podcastName` nullable and "either podcastId+podcastName or the news group" | Jon's intermediate variant | Rejected by Jon: `Episode.PodcastId` is the `Episodes` container's partition key (`/podcastId`, `Infrastructure/cosmos-db.bicep`; `EpisodeRepository` builds every partition key from it and refuses an empty one), a non-nullable `Guid` on `Episode` (`Class-Libraries/RedditPodcastPoster.Models/Episodes/Episode.cs`) set by `SetPodcastProperties`, so making it nullable changes the key and every reader, and a null partition key value is not a usable key. |
| **N2 (this ADR).** New `NewsPodcast` entity and container; `Episode.PodcastId` / `PodcastName` stay non-null and are **reused** (they hold the NewsPodcast's id and name); two new nullable members `newsOrganisationId` + `newsOrganisationName` on `Episode`, both null or both set; when set, the parent is a NewsPodcast | Jon's final direction | **Recommended.** Partition key and every existing reader are unaffected. |

Jon's words, 22 Dec 2026 (side chat): "it makes sense to have a news-podcast as news-show is a tv-show belonging to a news-org"; "there can be inheritance and/or interface shared by concrete types. new entity, new container"; "i think Episode CAN have a nullable news-org id & news-podcast id & news-podcast-name members"; "podcastId will now be nullable, same podcastName but there must be either a podcastId+podcastName OR newsOrgName+newsOrgId+newsPodcastId+newsPodcastName"; and finally "ok. maybe we should reuse podcastId and podcastName on Episode. we can handle the entity differently if newsOrgId+newsOrgName are non-null".

The first version of this ADR (21 Dec) recommended M1 and is superseded. Its routes, redirect and short-link mechanics carry over (adapted below), because the reader side does not care how the owner is stored.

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

Risk stated plainly: `IPodcastRepository` is `Podcasts`-only. With NewsPodcast in its own container, every place that resolves a parent by `podcastId` (submit, enrich, indexing, posting, episode get, public pages) must find a NewsPodcast too. The recommendation is a **composite read path** behind the existing abstraction (`IPodcastRepository.GetPodcast(id)` reads `Podcasts` then `NewsPodcasts`; `GetAll` unions, `Save` routes by runtime type) so the 88 consumers do not change. The cost is that the Podcast-only queries (by name, by file key, by channel id, all-ids for the indexer) each need a second container read; this is the main implementation risk and slice S3 isolates it. Whether any consumer binds to the concrete `PodcastRepository` or the `Podcasts` container directly is unverified and is the first check in S3a.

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

### 3. Episodes: still `Episode`s in `Episodes`, with two nullable org members

NewsPodcast episodes remain `Episode` rows in the existing `Episodes` container (partition `/podcastId`). They are not `NewsReport`s and not a new episode container.

- **`PodcastId` and `PodcastName` stay non-null and unchanged in meaning:** for a NewsPodcast episode they hold the NewsPodcast's id and name. The partition key, `EpisodeRepository` (`Replace` requires `PodcastId`), `GetByPodcastId`, counts, the Azure `Episodes` data source and every existing reader are untouched.
- **Two new nullable members on `Episode`:** `NewsOrganisationId` (`newsOrganisationId`) and `NewsOrganisationName` (`newsOrganisationName`), omitted from JSON when null (`WhenWritingNull`), so existing documents are unchanged. **Both null or both set**, enforced in **one** validator (`EpisodeParentLink.Validate(episode)`, called from `EpisodeRepository` save / replace and from `SetPodcastProperties`) with a `BusinessRules` test whose `DisplayName` states the rule. Set when the parent is a NewsPodcast; null for a Podcast.
- **Parent resolution routes on `NewsOrganisationId`:** non-null means the parent identified by `PodcastId` is a `NewsPodcast` (read from `NewsPodcasts`); null means a `Podcast` (read from `Podcasts`). `SetPodcastProperties(Podcast)` keeps working because `NewsPodcast : Podcast`, and gains an overload (or sets the two fields when the argument is a `NewsPodcast`).
- **The same id never exists in both containers.** Enforced by: (a) `PodcastRepository.Save` and `NewsPodcastRepository.Save` each do a point read of the other container (both partition `/id`, one cheap read) and refuse when the id exists there; (b) the transfer (section 4) is the only writer that creates a NewsPodcast from a Podcast id and does so under the single-flight `ParentKindTransferLock`, deleting the old row in the same job right after the verified copy (the backup holds the old row); (c) a `BusinessRules` test for the guard and a read-only audit query (NewsPodcast ids not in `Podcasts`) in the S10 preflight and after each batch. The composite read (section 1) prefers the container the episode's `NewsOrganisationId` names, so a stray duplicate cannot silently win.
- **Podcast semantics unchanged:** `Episode.Language` null = English (`EpisodeLanguageResolution`; a default-language change goes through `ApplyPodcastDefaultLanguageChange(previous, new)`); posting eligibility stays the **podcast** rule through `IPodcastEpisodeFilter`, never the `...CataloguePlayables` methods (`docs/catalogue-social-posting.md`); `contentKind` stays `Episode`; `podcast.Removed` stays the removal flag (same for `NewsPodcast.Removed`).
- **Surface of the member addition (every place that serializes or maps `Episode`):** `Episode` model and the Cosmos serializer; `Cloud/Api/Dtos/EpisodeDto.cs` and the other `[ExportContract]` episode DTOs, so `Tools/ContractExporter` regenerates the TypeScript, JSON Schema and Zod (major.minor line in `contracts/package.json` decides the release); the Api OpenAPI / Worker types in the Api repo; the website's episode types and pages; the public publisher record (`Console-Apps/CultPodcasts.DatabasePublisher`); the search records (`Class-Libraries/RedditPodcastPoster.Search/Models/EpisodeSearchRecord.cs`, `.../EntitySearchIndexer/D1Search/D1SearchDocument.cs`, `.../Search/Indexing/PlayableSearchSql.cs`). The exact list of DTOs and Worker types is unverified beyond these paths and is the first check in S1 and S5.

### 4. Migration of the three podcasts: the parent row moves, the episodes get two fields

The move is a **new target on the kind-transfer service** (`CatalogueParentKind.NewsPodcast`, `ParentKindTransferJobs` for status, #1665), which requires a `newsOrganisationId`. **The NewsPodcast keeps the podcast's `Id` and `FileKey`.**

Consequences: `Episode.PodcastId` is **not rewritten** (no partition change, no row re-created or deleted), so short ids, shortener keys (episode GUIDs), episode ids and posted / tweeted / Bluesky state are untouched. #1898 is satisfied by construction (`PostStateCarry.Carry` is not reached because no episode row is deleted); a test states "a transfer never changes an episode's id, post state or `podcastId`". Only the two org fields are set on each episode (a single-field patch so indexer state is not overwritten; this bumps `_ts`, so the search drip sees it).

Procedure, **one podcast at a time**, dry run first, **Jon's OK per batch** (as #1646):

1. **Read-only preflight (no writes):** podcast id, name, file key, episode count, KV redirect keys (by name and as a value), shortener sample values, target organisation (id, name, removed, same-named NewsShow), a name that decodes as a short id, an existing redirect source for `news/{org}/{name}`, `removed`, and the duplicate-id audit.
2. **Backup first:** a verified CosmosDbDownloader backup of `Podcasts`, `Episodes`, `NewsOrganisations`, plus the KV listing and the shortener keys of the podcast's episodes. Backup files are never modified.
3. **Move the parent:** write the `NewsPodcast` row (same id), read it back and compare, then delete the `Podcasts` row, under `ParentKindTransferLock`, so the id is in one container only. A crash between the two steps is resumed by the job (the composite read prefers the container named by the episode's org field, and the S9 audit catches a leftover).
4. **Set the two org fields on every episode** of the podcast (resumable, idempotent batches). Until finished, an episode with null org fields under a NewsPodcast id is read as a Podcast child and resolves to the NewsPodcast by id (the composite read also falls back by id); the audit lists any left.
5. **Redirects and short links** (section 6), then verify: old hub and one old episode 301 once, one short link in one hop, the org hub strip, the sitemap, the D1 org fields, no id or short id changed, the hourly indexer still runs the parent.
6. **Rollback** is the reverse move with the same machinery: set the episodes' org fields back to null, move the row back (`NewsPodcasts` to `Podcasts`, same id), reverse the redirect, restore short-link values (`Restore`). The backup is the last resort.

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

Principle: **no old URL and no posted link stops working; the only row deleted is the old `Podcasts` row, after a verified copy (section 4)**.

1. **KV redirects.** The transfer writes one redirect for the hub: key = the bare podcast name (existing podcast redirect key space), value `news/{org}/{name}`. A podcast name cannot contain `/`, so the value is unambiguous against today's bare values. The website's `/podcast/` branch of `renamedSeriesRedirect` is extended (not `movedToNews`): a value of the form `news/{org}/{name}` sends `/podcast/{name}` to `/news/{org}/{name}` and `/podcast/{name}/{id}` to `/news/{org}/{name}/{id}` with the **same unprefixed short id**, query kept. A new `CatalogueRedirectKind` builds it, with the loop guard (refused when `news/{org}/{name}` is already a redirect source).
2. **Earlier renames are repointed in the same step** (the `RepointTvRedirects` shape, #1774): every key whose bare value is the old name is repointed to the nested value in one KV pass, so `/podcast/A`, `/podcast/A/{id}`, `/podcast/B`, `/podcast/B/{id}` are all one hop. Inherited limits: the KV `GetAll` page limit and the 10,000-pair bulk cap.
3. **Short links (what tweets and posts carry).** The key is the episode GUID in base64 and never changes, so every posted short link keeps resolving. The transfer repoints each episode's key at `/news/{org}/{name}/{shortId}` via the existing `Redirect(podcastEpisode, sitePath)` shape so a click is one hop. `IShortnerService.Redirect` writes one key per call, so a bulk, resumable, idempotent path is added (batches under the KV cap). Until a batch finishes a click still works through the redirect (two hops). Rollback restores each default value (`Restore`).
4. **Posted state.** Episode rows are neither moved nor deleted (section 4; `podcastId` is not rewritten), so state stays exactly as it is; the guard test is above. A path that re-creates rows must call `PostStateCarry.Carry` in the same write (#1898).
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

- `contentKind` stays `Episode`. The D1 document gains nullable `newsOrganisationId` and `newsOrganisationName`, copied from the episode's two new members (the "null is omitted" convention of `newsShowId` / `newsShowName`). The org page Podcasts strip and an "in {org}" filter use them. `seriesName` / `podcastName` still come from `Episode.PodcastName`.
- **Azure unchanged** (a filterable field needs an index schema update and Jon's OK). The Azure data source still reads `Episodes`, so transferred episodes stay searchable; until `searchPrimaryEngine` flips to D1 an Azure result builds the legacy `/podcast/{name}/{id}` link, which 301s. No production Worker deploy or engine flip is part of this design.
- The org-field patch on each episode bumps `_ts`, which the D1 drip watches (`docs/search-platform/sync-and-replication.md`), so a refresh needs no extra push; this is tested in S4.

## Slices (each its own ticket with `Closes`; none filed)

Order is readers first, writers last (as #1652); deploy order within a feature is RPP, then Api, then website. Every PR carries a `BusinessRules` test whose `DisplayName` states its rule.

| Slice | Repo | Scope (one PR, ticket-sized) | Reaches RFR alone? | Depends on |
|-------|------|------------------------------|--------------------|------------|
| S1 | RPP | `Episode.NewsOrganisationId` / `NewsOrganisationName` (omitted when null), the one `EpisodeParentLink` validator and its business-rules test, DTO members on `Cloud/Api/Dtos/EpisodeDto.cs` and other `[ExportContract]` episode DTOs (contract line bump), search record fields. No behaviour. | yes | none |
| S2 | RPP | `NewsPodcast : Podcast` (ModelType 45), `INewsOrganisationChild` on `NewsShow` and `NewsPodcast`, `CatalogueParentKind.NewsPodcast`, container plumbing (bicep, settings, factory, validator, `NewsPodcastRepository`, DI, `CosmosContainerBackupCatalogue` and `DownloadContainerSelection`), cross-container duplicate-id guard. **Ships bicep: needs an Actions provision run before any package-only deploy (provision latch).** | yes | none (parallel to S1) |
| S3 | RPP | Composite parent resolver routing on `Episode.NewsOrganisationId`, behind `IPodcastRepository` / the episode paths. **Split:** S3a read and index path; S3b submit, enrich and posting path (88 `IPodcastRepository` consumers make one PR too large). S3b needs S3a merged. | S3a yes; S3b after S3a | S1, S2 |
| S4 | RPP + Api repo | DatabasePublisher `PublicKind.NewsPodcast` and public record; PublishR2 read-only check; D1 document org fields. **Split:** S4b Api repo D1 column and migration first (reader), then S4a RPP writer. | S4b alone; S4a after S4b deploys | S1, S2 |
| S5 | Api repo | Worker page-details and hub resolution for `/news/{org}/{name}[/{id}]` over typed lookups, chooser data, Podcasts strip data, OpenAPI / types for the new episode members | yes, against fixtures | S1 contract shape only |
| S6 | website | Routes, Podcasts strip, chooser, episode types, `kv-redirect.ts` nested-podcast value and `newspodcast/` key, canonical links | yes, against fixtures | S5 contract shape only |
| S7 | RPP | `CatalogueShortId` nested builders, redirect kinds with loop and same-name guards, short-link bulk repoint and restore, sitemap (independent of the command) | yes | S2 |
| S8 | RPP (Api) | Transfer target `NewsPodcast` with required organisation (parent move + episode patch + resume + rollback), `HasPodcasts` delete guard, `GET newsorganisation/{id}/podcasts`, organisation-rename cascade, NewsPodcast rename path, contracts export | after S1, S2, S3a, S7 merge | S1, S2, S3a, S7 |
| S9 | website | Admin transfer UI and org-podcast list | after the S8 contract | S8 |
| S10 | RPP data | The move: preflight, backup, one podcast at a time, Jon's OK per batch. A checklist ticket, not code. | n/a | S1 to S8 deployed (provisioned), S5 and S6 deployed, Jon's OK |

Landing order: S5 and S6 (readers) and S1 and S2 first, then S3a, S3b, S4b, S4a, S7, then S8, S9, then S10. The first version had eight slices (S1 to S8) for M1; this model adds the `Episode` member slice (S1), the container plumbing (S2), the composite resolver (S3, split) and splits S4.

## Decisions for Jon

1. **Approve N2:** a new `NewsPodcast` entity in its own `NewsPodcasts` container; `Episode.PodcastId` / `PodcastName` reused and non-null; two nullable `newsOrganisationId` + `newsOrganisationName` members on `Episode`, both-or-neither.
2. **Shape:** `NewsPodcast : Podcast` (sealed) plus `INewsOrganisationChild` shared with `NewsShow` (recommended), or an intermediate abstract base.
3. **Parent lookup:** composite resolver behind `IPodcastRepository` routing on the org field (recommended), or an explicit repository every consumer adopts.
4. **Duplicate-id invariant:** cross-container guard plus delete-after-verified-copy under the transfer lock (recommended), or keep the old `Podcasts` row deactivated through a soak (breaks "never in both").
5. **Reversibility:** transfer back and moving between organisations as curator actions (recommended), or rollback only.
6. **Search:** D1 org fields only, Azure unchanged (recommended), or approve an Azure schema update.
7. **Same name for a podcast and a show in one organisation:** P1 chooser (recommended), P2 show wins, P3 podcast wins.
8. **Names that decode as a short id:** refuse at transfer (recommended) or leave the edge.
9. **Rename key:** organisation-independent `newspodcast/{old}` with a global clash refusal (recommended) or organisation-qualified.
10. **Migration of the three podcasts:** one at a time, backup and your OK per batch, after readers are deployed and the container is provisioned.

## Consequences

- A new entity, container, repository, backup entry, publisher kind and ModelType; two new D1 fields, two KV redirect shapes and a bulk short-link repoint.
- The podcast pipeline is reused by subclassing, but parent resolution becomes a two-container read; that is the main cost and risk (S2).
- A transferred podcast has two URLs for life (the nested canonical and the flat 301). The flat key is never reused: a later podcast with the same name would otherwise be hijacked, so the loop guard and the create-time refusal of live redirect sources (#1768, #1787) also cover podcast names.
- Same-name pairs add a lookup and a chooser state to hub resolution, but the typed lookups make it simpler than the M1 model.
- Nothing here changes Reddit or Twitter posting, episode language, YouTube channel ownership rules or any production data.
