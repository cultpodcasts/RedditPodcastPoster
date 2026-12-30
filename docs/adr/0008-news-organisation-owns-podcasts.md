# ADR 0008: A news organisation owns podcasts, as a NewsPodcast entity

- **Status:** Accepted: Jon answered all ten choices on 24 Dec 2026 (see [Jon's decisions](#jons-decisions)); one follow-on question is [open](#open-questions). Design only; nothing implemented, nothing written to production. Implementation waits for D1 search (#1672).
- **Date:** 2026-12-21; revised 2026-12-22 (#1986) and 2026-12-24 (#2062)
- **Related:** #1672 (this design), #1986 (this revision), #1616 (NewsShow epic), #1652 (nested NewsShow routes), #1414 (NewsShow rename and redirect), #1761 (TvShow-owned-by-org removed), #1665 (kind-transfer job), #1898 (post state goes with the item), #1370 / #1615 (additional YouTube channels), #1765 (backup catalogue), [ADR 0002](0002-separate-catalogue-content-containers.md), [ADR 0003](0003-unified-playable-search-document.md)

## Options considered, and what is superseded

| Option | Shape | Outcome |
|--------|-------|---------|
| **M1.** Nullable `NewsOrganisationId` / `NewsOrganisationName` on `Podcast` | One container, no episode change | **Withdrawn** (Jon, 22 Dec). A news podcast is a distinct concrete type, as a news show is a TV show belonging to a news organisation. |
| **M3.** Convert to a `NewsShow` | Episodes become `NewsReport`s | Rejected: loses Spotify / Apple ids and the podcast pipeline; stays right for video-only programmes. |
| **N1.** New `NewsPodcast` entity and container, episodes carry a nullable `newsOrganisationId` / `newsPodcastId` / `newsPodcastName`, with `podcastId` / `podcastName` nullable and "either podcastId+podcastName or the news group" | Jon's intermediate variant | Rejected by Jon: `Episode.PodcastId` is the `Episodes` container's partition key (`/podcastId`, `Infrastructure/cosmos-db.bicep`; `EpisodeRepository` builds every partition key from it and refuses an empty one), a non-nullable `Guid` on `Episode` (`Class-Libraries/RedditPodcastPoster.Models/Episodes/Episode.cs`) set by `SetPodcastProperties`, so making it nullable changes the key and every reader, and a null partition key value is not a usable key. |
| **N2 (this ADR).** New `NewsPodcast` entity and container; `Episode.PodcastId` / `PodcastName` stay non-null and are **reused** (they hold the NewsPodcast's id and name); two new nullable members `newsOrganisationId` + `newsOrganisationName` on `Episode`, both null or both set; when set, the parent is a NewsPodcast | Jon's final direction | **Approved.** Partition key and every existing reader are unaffected. |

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

Jon chose a rebuilt shared parent: `Podcast` and `NewsPodcast` are siblings. `NewsPodcast` does **not** derive from `Podcast`.

- **New abstract base between `Publisher` and both kinds** (`PodcastBase`, name provisional). The members the podcast pipeline needs move from `Podcast` to the base (about 40), and pipeline code takes the base. This has its own slices, no behaviour change and no document shape change: S0a (#2281) adds the base, moves the members and takes it in `Episode.SetPodcastProperties` and the read-only podcast extensions, before `NewsPodcast` exists; S0b (#2283) takes it in the rest of the pipeline code that does not load or save the parent.
- **`NewsPodcast : PodcastBase`, sealed, own `ModelType` (the next free value when it is built), `[CosmosSelector(ModelType.NewsPodcast)]`.** It reuses every podcast-pipeline field and the whole podcast pipeline (index, enrich, Spotify / Apple / YouTube lookup, posting), and adds two members, `NewsOrganisationId` (required Guid) and `NewsOrganisationName` (denormalised), the same names and JSON (`newsOrganisationId` order 3, `newsOrganisationName` order 90) as `NewsShow`. It never holds a `CatalogueIndexingSource` `indexing` block (the podcast fields are its own settings).
  - Not chosen: `NewsPodcast : Podcast`. It is a smaller step, but makes every news podcast pass for a standalone podcast wherever a `Podcast` is asked for.
- **One new interface `INewsOrganisationChild`** (`Guid NewsOrganisationId`, `string? NewsOrganisationName`), implemented by `NewsShow` and `NewsPodcast`. It is what the organisation hub, the organisation-rename cascade and the `HasChildren` delete guard talk to, so the cascade code is written once. `NewsReport` stays as it is (it carries the id but is a playable, not a parent).
- **`IHasYouTubeIndexingSettings` unchanged:** `PodcastBase` holds the settings, so `YouTubeIndexing` returns itself, and `CatalogueParentYouTubeChannels.Of(parent)` and the channel-ownership and uniqueness checks gain one arm (main and additional channels of a NewsPodcast, same as a podcast).
- **What stays separate:** `TvShow` (own container, TV episodes, never news-parented), `NewsShow` (video news programme, `NewsReport` playables), `NewsOrganisation`, `Film`. NewsPodcast is not a NewsShow, not a TvShow, and not a nullable link on `Podcast`.
- **`CatalogueParentKind`** gains `NewsPodcast` as a submit / routing / transfer target (JSON name `NewsPodcast`; no integer values), alongside the existing `TvShow`, `NewsOrganisation`, `NewsShow`. A kind transfer to it needs an organisation (see section 4).

**Repositories (not one composite lookup).** There is an all-kinds repository (podcasts and news podcasts) and a repository per kind (podcast, news podcast); each caller uses the one that fits. The 88 files that take `IPodcastRepository` today each choose. The all-kinds reads by name, file key, channel id and all-ids need both containers; this is the main implementation risk and slice S3 isolates it. Search tells the kinds apart from indexed members and can query all of them. Whether any consumer binds to the concrete `PodcastRepository` or the `Podcasts` container directly is unverified and is the first check in S3a.

**Episode repositories.** Jon, 24 Dec 2026 (#1672): "search-index queries can take advantage of indexed members to determine if is a news-podcast-episode or not. can search all podcast types. we could have a repository for all-podcast-episodes, but also a news-podcast-episode repository, and a podcast-episode repository. it depends". The #1672 comment records it as: not one composite lookup for everything; provide an all-kinds repository plus specific news-podcast and podcast repositories, and each caller uses the one that fits. All three episode repositories read and write the one `Episodes` container (partition `/podcastId`; no data moves): all-podcast-episodes returns every row, as `IEpisodeRepository` does today; news-podcast-episode returns only rows with `newsOrganisationId` set; podcast-episode returns only rows without it. Slice S3c builds them.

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
- **Parent resolution routes on `NewsOrganisationId`:** non-null means the parent identified by `PodcastId` is a `NewsPodcast` (read from `NewsPodcasts`); null means a `Podcast` (read from `Podcasts`). `SetPodcastProperties` takes `PodcastBase` and sets the two fields when the argument is a `NewsPodcast`.
- **One id, one container, except during a transfer.** `PodcastRepository.Save` and `NewsPodcastRepository.Save` each do a point read of the other container (both partition `/id`) and refuse when the id exists there. The transfer (section 4) has to write the second row before it deletes the first, so it uses a named transfer-only write path that skips that check and requires the held `ParentKindTransferLock` and its job. Both rows therefore exist for a window, and after a crash in it until the job is resumed. While a job is open, every read of that id, all-kinds and per-kind alike, returns one row: the source row until the job records the copy as verified, the destination row after (so the per-kind repository of the other side returns nothing for it). Writes to that id other than the transfer's own are refused (409, retry), and the transfer compares the two rows again just before it deletes the source. The job record of an unfinished transfer does not expire (the 7-day expiry of `ParentKindTransferJobs` starts when it finishes), so the verified state cannot be lost while two rows exist. The same rule applies to rollback. With no open job a duplicate is a fault: a read-only audit query (NewsPodcast ids not in `Podcasts`) runs in the S10 preflight and after each batch. Business-rules tests cover the guard, the transfer-only path and the one-row-per-id read.
- **Podcast semantics unchanged:** `Episode.Language` null = English (`EpisodeLanguageResolution`; a default-language change goes through `ApplyPodcastDefaultLanguageChange(previous, new)`); posting eligibility stays the **podcast** rule through `IPodcastEpisodeFilter`, never the `...CataloguePlayables` methods (`docs/catalogue-social-posting.md`); `contentKind` stays `Episode`; `podcast.Removed` stays the removal flag (same for `NewsPodcast.Removed`).
- **Surface of the member addition (every place that serializes or maps `Episode`):** `Episode` model and the Cosmos serializer; `Cloud/Api/Dtos/EpisodeDto.cs` and the other `[ExportContract]` episode DTOs, so `Tools/ContractExporter` regenerates the TypeScript, JSON Schema and Zod (major.minor line in `contracts/package.json` decides the release); the Api OpenAPI / Worker types in the Api repo; the website's episode types and pages; the public publisher record (`Console-Apps/CultPodcasts.DatabasePublisher`); the search records (`Class-Libraries/RedditPodcastPoster.Search/Models/EpisodeSearchRecord.cs`, `.../EntitySearchIndexer/D1Search/D1SearchDocument.cs`, `.../Search/Indexing/PlayableSearchSql.cs`). The exact list of DTOs and Worker types is unverified beyond these paths and is the first check in S1 and S5.

### 4. Migration of the three podcasts: the parent row moves, the episodes get two fields

The move is a **new target on the kind-transfer service** (`CatalogueParentKind.NewsPodcast`, `ParentKindTransferJobs` for status, #1665), which requires a `newsOrganisationId`. **The NewsPodcast keeps the podcast's `Id` and `FileKey`.**

Consequences: `Episode.PodcastId` is **not rewritten** (no partition change, no row re-created or deleted), so short ids, shortener keys (episode GUIDs), episode ids and posted / tweeted / Bluesky state are untouched. #1898 is satisfied by construction (`PostStateCarry.Carry` is not reached because no episode row is deleted); a test states "a transfer never changes an episode's id, post state or `podcastId`". Only the two org fields are set on each episode (a single-field patch so indexer state is not overwritten; this bumps `_ts`, so the search drip sees it).

Procedure, **one podcast at a time**, dry run first, **Jon's OK per batch** (as #1646):

1. **Read-only preflight (no writes):** podcast id, name, file key, episode count, KV redirect keys (by name and as a value), shortener sample values, target organisation (id, name, removed, same-named NewsShow), a name that decodes as a short id, an existing redirect source for `news/{org}/{name}`, `removed`, and the duplicate-id audit.
2. **Backup first:** a verified CosmosDbDownloader backup of `Podcasts`, `Episodes`, `NewsOrganisations`, plus the KV listing and the shortener keys of the podcast's episodes. Backup files are never modified.
3. **Move the parent:** under `ParentKindTransferLock`, write the `NewsPodcast` row (same id) through the transfer-only path, read it back and compare, record it verified on the job, then delete the `Podcasts` row. A crash between the steps is resumed by the job; meanwhile lookups return one row (section 3).
4. **Set the two org fields on every episode** of the podcast (resumable, idempotent batches). Until finished, an episode with null org fields under a NewsPodcast id resolves by id through the all-kinds repository; the audit lists any left.
5. **Redirects and short links** (section 6), then verify: old hub and one old episode 301 once, one short link in one hop, the org hub strip, the sitemap, the D1 org fields, no id or short id changed, the hourly indexer still runs the parent.
6. **Rollback** (also the curator action of section 6) is the reverse move with the same machinery and the same window rule: set the episodes' org fields back to null, move the row back (`NewsPodcasts` to `Podcasts`, same id), reverse the redirect, restore short-link values (`Restore`). The backup is the last resort.

### 5. Routes and shared names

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
- **A name shared by a show and a podcast opens one page** at `/news/{org}/{name}` listing the episodes of both (query by name across types): no chooser, no winner, no `?type=` forms. It is expected to be rare. A same-name pair is allowed and reported (`nameSharedWithNewsShow: true` in the transfer outcome). News **show** names stay globally unique (`docs/news-show-rename.md`); a news podcast name need only be unique within its organisation.
- Whole-site: search results, the shortener, the sitemap, page-details responses and "Part of {org}" take the canonical nested path; the flat path always 301s.

### 6. Old links, short links and tweets

Principle: **no old URL and no posted link stops working; the only row deleted is the old `Podcasts` row, after a verified copy (section 4)**.

1. **KV redirects.** The transfer writes one redirect for the hub: key = the bare podcast name (existing podcast redirect key space), value `news/{org}/{name}`. A podcast name cannot contain `/`, so the value is unambiguous against today's bare values. The website's `/podcast/` branch of `renamedSeriesRedirect` is extended (not `movedToNews`): a value of the form `news/{org}/{name}` sends `/podcast/{name}` to `/news/{org}/{name}` and `/podcast/{name}/{id}` to `/news/{org}/{name}/{id}` with the **same unprefixed short id**, query kept. A new `CatalogueRedirectKind` builds it, with the loop guard (refused when `news/{org}/{name}` is already a redirect source).
2. **Earlier renames are repointed in the same step** (the `RepointTvRedirects` shape, #1774): every key whose bare value is the old name is repointed to the nested value in one KV pass, so `/podcast/A`, `/podcast/A/{id}`, `/podcast/B`, `/podcast/B/{id}` are all one hop. Inherited limits: the KV `GetAll` page limit and the 10,000-pair bulk cap.
3. **Short links (what tweets and posts carry).** The key is the episode GUID in base64 and never changes, so every posted short link keeps resolving. The transfer repoints each episode's key at `/news/{org}/{name}/{shortId}` via the existing `Redirect(podcastEpisode, sitePath)` shape so a click is one hop. `IShortnerService.Redirect` writes one key per call, so a bulk, resumable, idempotent path is added (batches under the KV cap). Until a batch finishes a click still works through the redirect (two hops). Rollback restores each default value (`Restore`).
4. **Posted state.** Episode rows are neither moved nor deleted (section 4; `podcastId` is not rewritten), so state stays exactly as it is; the guard test is above. A path that re-creates rows must call `PostStateCarry.Carry` in the same write (#1898).
5. **Renames.** The stored values carry names, so they are repointed in the same pass:
   - NewsPodcast renamed (A to B in organisation O): an organisation-qualified key, `newspodcast/{O}/{A}`, with the bare new name `B`, read by the website for a non-id second segment alongside `newsshow/`; refused (409) when the key exists or another news podcast in **that organisation** has the old name. Redirect values `news/O/A` become `news/O/B` and short-link values `/news/O/A/{id}` become `/news/O/B/{id}` (resumable batches).
   - Organisation renamed (O to P): the website already rewrites the organisation segment of a visited URL; the organisation rename also rewrites each attached NewsPodcast's redirect value `news/O/{name}` to `news/P/{name}` (one bulk write) and its short-link values in resumable batches, and rewrites the organisation part of each `newspodcast/{O}/...` key, and cascades `NewsOrganisationName` through `INewsOrganisationChild` (a single-field patch so indexer state is not overwritten), so every old URL stays one hop.
   - Redirect sources (retired names only; two live items may share a name): create / rename refuse a news podcast name that is a live `newsshow/{name}` source or a live `newspodcast/{O}/{name}` source in its organisation, and a show name that is a live `newspodcast/{O}/{name}` source in that show's organisation. A rename of one of two live items that share a name is [open question 1](#open-questions).
6. **Curator actions** move a NewsPodcast between organisations, or transfer it back to a standalone podcast. A move rewrites its redirect keys to the new organisation and repoints the previous nested path to the new one (one hop). A transfer back writes the reverse redirect `/news/{org}/{name}[/{id}]` to `/podcast/{name}[/{id}]`, loop-guarded, and restores short-link values.
7. **Sitemap.** A NewsPodcast is listed once by its nested hub URL (`docs/sitemap.md`); its `/podcast/{name}` entry is dropped (it 301s). A same-name pair is listed once.

### 7. Admin API surface (CQRS)

A command returns an empty 202 or a command outcome, never the resource; the client then GETs it (AGENTS.md CQRS).

- Transfer to NewsPodcast uses the existing kind-transfer enqueue (`ParentKindTransferJobs`, #1665) with target `NewsPodcast` and a required `newsOrganisationId`; status is the existing job read. Permission `curate`, as the shows list. Final route names are a slice decision.
- `GET newsorganisation/{id}/podcasts` (curate) beside `.../shows`: id, name, file key, latest released, removed (a single-partition-free query over `NewsPodcasts` by `newsOrganisationId`; the volume is small, unverified).
- Organisation delete gains `HasPodcasts` (409) beside `HasShows`, through `INewsOrganisationChild`.
- Refused (400/404/409): organisation unknown or removed; podcast removed; name that decodes as a short id; the nested key is a live redirect source. A transfer back whose name is taken in the flat podcast space (already a standalone podcast, or a flat redirect for another organisation's podcast) is refused (409); the curator renames it first ([Jon's decision](#jons-decisions) 11).
- The generic `PATCH podcast/{podcastId}` keeps working on a NewsPodcast through the all-kinds repository (both kinds share `PodcastBase`); `PATCH` of `newsOrganisationId` is **not** accepted there (moving between organisations is its own command with the redirect work).

### 8. Search

- `contentKind` stays `Episode`. The D1 document gains nullable `newsOrganisationId` and `newsOrganisationName`, copied from the episode's two new members (the "null is omitted" convention of `newsShowId` / `newsShowName`). The org page Podcasts strip and an "in {org}" filter use them. `seriesName` / `podcastName` still come from `Episode.PodcastName`.
- **Azure unchanged** (a filterable field needs an index schema update and Jon's OK). The Azure data source still reads `Episodes`, so transferred episodes stay searchable; until `searchPrimaryEngine` flips to D1 an Azure result builds the legacy `/podcast/{name}/{id}` link, which 301s. No production Worker deploy or engine flip is part of this design.
- The org-field patch on each episode bumps `_ts`, which the D1 drip watches (`docs/search-platform/sync-and-replication.md`), so a refresh needs no extra push; this is tested in S4.

## Slices (each its own ticket with `Closes`; none filed)

Order is readers first, writers last (as #1652); deploy order within a feature is RPP, then Api, then website. Every PR carries a `BusinessRules` test whose `DisplayName` states its rule.

| Slice | Repo | Scope (one PR, ticket-sized) | Reaches RFR alone? | Depends on |
|-------|------|------------------------------|--------------------|------------|
| S0a | RPP | `PodcastBase` (#2281): move the shared members out of `Podcast`; `SetPodcastProperties` and the read-only podcast extensions take the base. No behaviour or document change. | yes | none |
| S0b | RPP | Pipeline code that does not load or save the parent takes `PodcastBase` (#2283). Code that loads or saves moves in S3a / S3b. No behaviour change. | after S0a | S0a (#2281) |
| S1 | RPP | `Episode.NewsOrganisationId` / `NewsOrganisationName` (omitted when null), the one `EpisodeParentLink` validator and its business-rules test, DTO members on `Cloud/Api/Dtos/EpisodeDto.cs` and other `[ExportContract]` episode DTOs (contract line bump), search record fields. No behaviour. | yes | none |
| S2 | RPP | `NewsPodcast : PodcastBase` (next free ModelType), `INewsOrganisationChild` on `NewsShow` and `NewsPodcast`, `CatalogueParentKind.NewsPodcast`, container plumbing (bicep, settings, factory, validator, `NewsPodcastRepository`, DI, `CosmosContainerBackupCatalogue` and `DownloadContainerSelection`), cross-container duplicate-id guard and transfer-only write path. **Ships bicep: needs an Actions provision run before any package-only deploy (provision latch).** | yes | S0a (parallel to S1) |
| S3 | RPP | All-kinds and per-kind repositories, one row per id while a job is open, parent resolution on `Episode.NewsOrganisationId`. **Split:** S3a read and index path; S3b submit, enrich and posting path (88 `IPodcastRepository` consumers make one PR too large). S3b needs S3a merged. | S3a yes; S3b after S3a | S0b (#2283), S1, S2 |
| S3c | RPP | Episode repositories: all-podcast-episodes, news-podcast-episode and podcast-episode over the `Episodes` container, and each caller moved to the one that fits. | yes | S1, S3a |
| S4 | RPP + Api repo | DatabasePublisher `PublicKind.NewsPodcast` and public record; PublishR2 read-only check; D1 document org fields. **Split:** S4b Api repo D1 column and migration first (reader), then S4a RPP writer. | S4b alone; S4a after S4b deploys | S1, S2 |
| S5 | Api repo | Worker page-details and hub resolution for `/news/{org}/{name}[/{id}]` over typed lookups, the combined same-name page, Podcasts strip data, OpenAPI / types for the new episode members | yes, against fixtures | S1 contract shape only |
| S6 | website | Routes, Podcasts strip, the combined same-name page, curator transfer and move buttons' redirect handling, episode types, `kv-redirect.ts` nested-podcast value and `newspodcast/` key, canonical links | yes, against fixtures | S5 contract shape only |
| S7 | RPP | `CatalogueShortId` nested builders, organisation-qualified redirect kinds with loop guards, short-link bulk repoint and restore, sitemap (independent of the command) | yes | S2 |
| S8 | RPP (Api) | Transfer target `NewsPodcast` with required organisation (parent move + episode patch + resume + rollback), transfer back and move between organisations, `HasPodcasts` delete guard, `GET newsorganisation/{id}/podcasts`, organisation-rename cascade, NewsPodcast rename path, contracts export | after S1, S2, S3a, S7 merge | S1, S2, S3a, S7 |
| S9 | website | Admin transfer UI and org-podcast list | after the S8 contract | S8 |
| S10 | RPP data | The move: preflight, backup, one podcast at a time, Jon's OK per batch. A checklist ticket, not code. | n/a | S1 to S8 deployed (provisioned), S5 and S6 deployed, Jon's OK |

Landing order: S0a first, S5 and S6 (readers) and S1, then S0b (#2283) and S2, then S3a, S3b, S3c, S4b, S4a, S7, then S8, S9, then S10. The first version had eight slices (S1 to S8) for M1; this model adds the shared-base slices (S0a, S0b), the `Episode` member slice (S1), the container plumbing (S2), the repositories (S3, split) and splits S4.

## Jon's decisions

Answered 24 Dec 2026 (quoted in the #1672 comments).

1. **Model:** approved. A separate `NewsPodcast` kind and container; `Episode.PodcastId` / `PodcastName` reused; two nullable organisation members on `Episode`.
2. **Shape:** a rebuilt shared abstract parent, with `Podcast` and `NewsPodcast` as siblings.
3. **Repositories:** an all-kinds repository plus per-kind repositories, for episodes (Jon's words, section 1) and, as the #1672 comment records it, for the parents; each caller uses the one that fits.
4. **Old row:** removed after a verified copy, under the transfer lock, with a backup first. Not permission to run a migration or delete.
5. **Reversibility:** curator actions to transfer back and to move between organisations.
6. **Search:** D1 organisation fields only; Azure unchanged.
7. **Shared name:** one page lists both.
8. **Names that decode as a short id:** refused at transfer.
9. **Rename keys:** per organisation; a move between organisations rewrites them.
10. **Migration:** one at a time, each with a backup and Jon's OK. Not approval to run any of it.
11. **Transfer back to a taken name:** refused (409); rename first. Answered 25 Dec 2026 (#1672 comment): "Refuse (Recommended)".

## Open questions

For Jon; not yet decided.

1. A news podcast and a show share a name in one organisation and one of them is renamed. The hub `/news/{org}/{name}` still belongs to the other, so no hub redirect can be written for the old name. Recommended: the page stays with the one that keeps the name, and old episode links of the renamed one are followed by their id.

## Consequences

- A new entity, container, repository, backup entry, publisher kind and ModelType; two new D1 fields, two KV redirect shapes and a bulk short-link repoint.
- The podcast pipeline is reused through the shared base; the shared base and all-kinds reads are the main cost and risk (S0a, S0b, S3).
- A transferred podcast has two URLs for life (the nested canonical and the flat 301). The flat key is never reused: a later podcast with the same name would otherwise be hijacked, so the loop guard and the create-time refusal of live redirect sources (#1768, #1787) also cover podcast names.
- A same-name pair costs a second lookup on the hub page.
- Nothing here changes Reddit or Twitter posting, episode language, YouTube channel ownership rules or any production data.
