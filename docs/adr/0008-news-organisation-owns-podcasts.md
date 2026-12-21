# ADR 0008: A news organisation owns podcasts (model, routes, redirects, search)

- **Status:** Proposed (design only, awaiting Jon's approval; nothing implemented, nothing written to production)
- **Date:** 2026-12-21
- **Related:** #1672 (this ticket), #1616 (NewsShow epic), #1652 (nested NewsShow routes), #1414 (NewsShow rename and redirect), #1761 (TvShow-owned-by-org removed), #1665 (kind-transfer job ttl), #1898 (post state goes with the item), #1370 / #1615 (additional YouTube channels), [ADR 0002](0002-separate-catalogue-content-containers.md), [ADR 0003](0003-unified-playable-search-document.md)

## Context

Some outlets run a news desk and podcasts under one brand. In The News, Telegraph and Belfast Telegraph are standalone `/podcast/{name}` parents today (ticket text; the production state of those three is **unverified**, no production read was made). Curators want them under the news organisation: a hub section, search parentage and an admin attach/detach without scripts.

Rulings that bind this design (all from the ticket and its links):

- 12 Dec 2026: a TV show is **never** parented by a news organisation; a show that belongs to one is a NewsShow (#1616, #1761). The facet-model link to #1414 is **withdrawn**. This ADR does not reopen that: a podcast keeps kind Episode and is not a TvShow (AGENTS.md domain conventions).
- 14 Dec 2026: the ticket asked Jon to pick A (link only, flat `/podcast/...` URLs), B (nested routes with 301s) or C (no). **16 Dec 2026: Jon chose B, design only.**
- 19 Dec 2026, Jon's direction: (1) a news-organisation-owned podcast uses the same slot as a news show: hub `/news/{org}/{name}`, episodes `/news/{org}/{name}/{id}` (not `/news/{org}/podcast/{name}`); (2) the design may define routes across the whole site; (3) it MUST state how old links redirect, especially short links and tweets already posted: **short links are re-pointed** (settled, not a choice), items move, and posted state stays with the item (#1898); (4) the same name for a podcast and a news show in one organisation is fine (no uniqueness rule), search queries both types and results state their type; this ADR proposes what a typed URL opens when both exist, for Jon to pick.

## What exists today (verified against `origin/main` b1c0f2887)

| Fact | Where |
|------|-------|
| `Podcast`, `NewsOrganisation`, `NewsShow`, `TvShow`, `Film` all derive from `Publisher` (FileKey, Name, Removed, Language ...). `Podcast` has **no** news-organisation member. | `Class-Libraries/RedditPodcastPoster.Models/Catalogue/Publisher.cs`, `.../Podcasts/Podcast.cs` |
| `NewsShow.NewsOrganisationId` is required and a report under the show carries the same id; `NewsShow` has its own `indexing` and `additionalYouTubeChannels`. | `.../News/NewsShow.cs` |
| `NewsOrganisation` and `Podcast` both carry `AdditionalYouTubeChannels`; TV shows do not. Ownership and playlist-scope decisions go through `CatalogueParentYouTubeChannels.Of(...)`. | `.../News/NewsOrganisation.cs`, `.../Podcasts/Podcast.cs`, `.../Catalogue/CatalogueParentYouTubeChannels.cs`, `docs/news-organisation-multiple-youtube-channels.md` |
| Podcast kind transfer targets are only `TvShow` or `NewsOrganisation`; `NewsShow` is "never a direct podcast transfer target" (a show needs an organisation the transfer does not supply). A kind transfer **converts** the podcast: episodes become TV episodes or news reports. | `.../Catalogue/CatalogueParentKind.cs`, `Cloud/Api/Services/Podcasts/PodcastKindTransferService.cs` |
| `POST episode/{podcastId}/{episodeId}/news` and `POST podcast/{podcastId}/news` move chosen episodes into an organisation as `NewsReport`s with the same ids; the podcast row stays. | `docs/move-to-news.md` |
| Org hub lists shows through `GET newsorganisation/{id}/shows` (`curate`); the organisation delete is refused with `HasShows` while it owns shows. `PATCH podcast/{podcastId:guid}` exists. | `Cloud/Api/Controllers/NewsOrganisationController.cs`, `Cloud/Api/Controllers/PodcastController.cs`, `Cloud/Api/Services/News/NewsOrganisationDeleteService.cs` |
| Site paths: podcast hub `/podcast/{name}`; org hub `/news/{org}`; show hub `/news/{org}/{show}`; show report `/news/{org}/{show}/{n-id}`; desk report `/news/{org}/{n-id}`. Podcast episode short id is the unprefixed 16-byte GUID base64url; Film/TV/News prepend `f`/`t`/`n`. `TryDecode` returns kind null (= Episode) for the unprefixed form. | `Class-Libraries/RedditPodcastPoster.UrlShortening/Extensions/CatalogueShortId.cs`, `CataloguePlayableSiteLink.cs` |
| The shortener key is the episode id (base64) and is never overwritten by `Write` (existing key left alone); `Redirect(podcastEpisode, sitePath)` repoints one key at any root-relative site path (used by the film move). Default value is `{podcastSafeName}/{episodeId}`. | `.../UrlShortening/Services/ShortnerService.cs`, `ShortnerEpisodePath.cs`, `Cloud/Api/Services/Episodes/EpisodeFilmMoveService.cs` |
| KV redirects: podcast keys are the bare old name; `news/`, `tv/`, `film/`, `newsshow/` keys carry a prefix; a podcast name cannot contain `/`. A TV-to-NewsShow move writes `tv/{old}` with value `news/{org}/{show}` and repoints earlier `tv/*` renames so every old URL is one hop (#1770, #1774). A key cannot be a redirect source twice (loop guard); the single bulk write is bounded by Cloudflare KV's 10,000-pair cap. | `Class-Libraries/RedditPodcastPoster.CloudflareRedirect/Models/CatalogueRedirect.cs`, `docs/news-show-rename.md` |
| Search records carry `contentKind`, `seriesName`, `podcastName`, `newsShowId`, `newsShowName` (news reports only). There is **no** organisation id or name field on a podcast-episode record. D1 mirrors `contentKind`, `seriesName`, `newsShowId`, `newsShowName`. | `Class-Libraries/RedditPodcastPoster.Search/Models/EpisodeSearchRecord.cs`, `.../EntitySearchIndexer/D1Search/D1SearchDocument.cs`, `.../Extensions/CataloguePlayableSearchDocument.cs` |
| The weekly sitemap lists podcast hubs `/podcast/{name}`, org hubs and show hubs, no item pages. | `docs/sitemap.md` |
| Website redirect reader: the `/podcast/` branch reads KV key `{old}` and builds `/podcast/` + the **bare** value + the rest of the path, so a value `news/{org}/{name}` would become `/podcast/news/...`. The `movedToNews` regex (`news/{org}/{show}`) is used only for `tv/` keys and re-prefixes the TV id as a news id. `/news/{org}[/rest]` reads `news/{org}` and, for a non-id second segment, `newsshow/{show}`; `usableRename` rejects any value containing `/`. Read on the default branch via `gh api`. | website `cultpodcasts/src/app/kv-redirect.ts` |
| Api Worker: a 2-segment news path whose second segment is a UUID or catalogue short id is an item, otherwise a hub; a news hub name is always an organisation (a show is reachable only nested under its outlet). The D1 search schema has `news_show_id` / `news_show_name` (migration 0004) and no organisation column; migrations run to `0007_podcast_ids.sql`. Read on the default branch via `gh api`. | Api `src/hubPageDetails.ts`, `workers/search/migrations/` |

**Still unverified (data or behaviour not readable by this session):** how the Worker resolves a shortener value into a page, website route resolution and org hub UI beyond `kv-redirect.ts`, the production existence and episode counts of the three podcasts and their organisations, the live shortener and KV contents, and whether podcast names are unique across organisations. Each slice below that depends on them starts with a read-only check.

## Options

### 1. Domain model

| Option | Shape | Verdict |
|--------|-------|---------|
| **M1. Foreign key on the podcast** | `Podcast.NewsOrganisationId` (Guid?, omitted when null) plus denormalised `NewsOrganisationName`. A podcast is in at most one organisation. The podcast keeps its id, container, kind (Episode) and its episodes. | **Recommended** |
| M2. Membership list on the organisation | `NewsOrganisation.PodcastIds[]` | Rejected: two writers for one fact, drift on delete and move, and a hub read must still fetch each podcast. |
| M3. Model the programme as a NewsShow | A podcast kind-transfer or move that turns the podcast into a NewsShow and its episodes into NewsReports | Not an alternative for audio podcasts (kind changes to NewsReport, podcast service ids and Spotify/Apple presence are lost, a transfer must supply an organisation). It stays the right route for a video-only news programme; use the existing moves. |
| M4. No ownership (ticket Option C) | Podcasts stay standalone | Overridden by Jon's 16 Dec direction (B). |

Why M1 fits the existing rules:

- **Same as NewsShow attachment where it matters:** the child holds the owning organisation id and a denormalised name (`NewsShow.NewsOrganisationId` / `NewsOrganisationName`); an organisation rename cascades the name; an organisation delete is refused while it owns children (`HasShows`, new `HasPodcasts`).
- **Not the withdrawn TvShow facet:** it is not a search facet standing in for a different kind. The podcast stays kind Episode; `contentKind` is unchanged. A guard test states: a podcast's news organisation is its own parent link and never turns an episode into a NewsReport.
- **YouTube channel rules unchanged:** attaching changes no channel claim. The organisation's and the podcast's own `AdditionalYouTubeChannels` stay where they are; uniqueness and the channel-wide guard already look at podcast **and** news-organisation main and additional channels. Nothing is merged into the organisation, and no parent-specific field is added to the shared `CatalogueIndexingSource`. Playlist scope still goes through `CatalogueParentYouTubeChannels.Of(parent).PlaylistIdOn(channelId)`.
- **No episode move, so no social-post-state risk:** episodes stay in `Episodes` under the same `podcastId`; posted / tweeted / Bluesky flags and ids are untouched (#1898 only bites when an episode row is deleted or re-created, which this never does). `Episode.Language` is not touched (null stays English).
- **Posting eligibility unchanged:** still a podcast episode, still the YouTube/Spotify rule and the shortener link (AGENTS.md), not the catalogue-playable rule.

Rules for the command (admin API, CQRS):

- A command with an empty 202 / outcome, never the podcast: `POST podcast/{podcastId}/newsorganisation` with `{ newsOrganisationId }` (attach or move to another organisation) and `DELETE podcast/{podcastId}/newsorganisation` (detach). The client then `GET`s the podcast. (A `PATCH podcast/{id}` field is the alternative; a dedicated command is preferred because it needs a redirect, a short-link repoint and a cascade, which the generic PATCH does not.) Permission `curate`, as the shows list. Final route names are a slice decision.
- Refused (400/404/409): organisation unknown or removed; podcast removed (`podcast.Removed` is the flag); a podcast name containing `/` is already impossible; the new nested key is a live redirect source (the existing loop guard, below).
- Idempotent and resumable: write order is cascade-safe (denorm, redirect, short links, then the podcast field last), as the TV-to-NewsShow move writes the redirect before deleting rows.
- Detach and move between organisations are allowed (Decision 4).

### 2. Admin API surface and hub listing

- `GET newsorganisation/{id}/podcasts` (curate) beside `.../shows`: lists attached podcasts (id, name, file key, latest released, removed). Query over `Podcasts` by `newsOrganisationId` (container partition key is `/id`, so a cross-partition query; the set per organisation is small, **but the volume is unverified**).
- Organisation `DELETE` gains `HasPodcasts` (409), the same shape as `HasShows`.
- Organisation rename cascades `newsOrganisationName` onto its podcasts (`NewsShow` has `PatchNewsOrganisationName`; add the Podcast equivalent as a single-field patch so indexer state is not overwritten) **and repoints the stored redirect and short-link values that carry the organisation name** (see "Renames" below). The cascade is not only a name copy.
- Podcast rename while attached is its own path (see "Renames"): the existing flat podcast redirect alone is not enough.
- Hub: the org page gets a **Podcasts** strip beside the Shows strip. Attached podcast episodes do **not** join the org's report feed by default (the org hub query is `contentKind=NewsReport AND seriesName={org}` per #1616; widening it changes what every news hub shows). See Decision 5.

### 3. Routing (given by Jon, 19 Dec)

| Page | Path |
|------|------|
| Org hub | `/news/{org}` (lists reports, shows and podcasts) |
| Podcast hub, attached | `/news/{org}/{name}` |
| Podcast episode, attached | `/news/{org}/{name}/{shortId}` with the **unprefixed** podcast short id |
| Show hub / show report | `/news/{org}/{show}` and `/news/{org}/{show}/{n-id}` (unchanged) |
| Desk report | `/news/{org}/{n-id}` (unchanged) |
| Unattached podcast | `/podcast/{name}[/{shortId}]` (unchanged) |

- The kind lives in the short id, the shape #1652 implemented for news shows (the 11 Dec #1414 comment that first stated it belonged to the withdrawn TV facet model, so it is not relied on): an unprefixed id is an Episode, `n` a news report. The site and Api Worker already decode this (`CatalogueShortId.TryDecode`); the same-name case below is the only ambiguity.
- The existing 2-segment rule (#1652: a second segment that parses as a catalogue short id or GUID is a desk item, otherwise a show hub) stays; a name that happens to decode as a short id (22 or 23 base64url characters) is a pre-existing edge, now shared by podcasts. Attach should refuse such a name (a 400 with a clear message) rather than guess.
- `CatalogueShortId` gains one builder for the nested podcast hub and episode paths (the slug encoder is shared, as for `NewsShowHubPath`/`NewsShowReportPath`), so website, Worker and RPP agree. Podcast social posts keep using the shortener (no site-link change), see below.
- The whole-site picture (Jon allowed it): search results, the shortener, the sitemap, the page-details responses and the "Part of {org}" display all take the canonical nested path for an attached podcast; the flat path always 301s.

### 4. Same name for a podcast and a news show in one organisation (Jon's rule (4); needs his pick)

No uniqueness rule is added for this pair. (News **show** names stay globally unique, case-insensitive: `docs/news-show-rename.md`. Two shows may never share a name; a podcast and a show may, so that guard is untouched.) Both have the hub `/news/{org}/{name}`. What a typed URL opens:

| Option | Behaviour | Consequence |
|--------|-----------|-------------|
| **P1. Chooser** | A small page lists both ("Show: ...", "Podcast: ...") each with its own link | **Recommended.** Nothing becomes unreachable. The canonical link for each, used by search and the sitemap, is `/news/{org}/{name}?type=show` / `?type=podcast` (query is only for disambiguation, and only emitted for a name that exists in both types). Costs one extra resolve (show lookup plus podcast lookup) per 2-segment hub request. |
| P2. Show wins | The show hub opens; the podcast hub is reached only via `?type=podcast` | Simple and matches "show wins within org" in #1652 (that rule was show vs desk id), but a bare podcast link, such as a tweet that redirected there, shows the wrong page. |
| P3. Podcast wins | Mirror of P2 | Same issue, reversed; hides a news programme. |

Episode URLs are never ambiguous (the short id carries the kind). A same-name pair is **not** created by the attach command or the show create command; it is allowed and counted: the attach response reports `nameSharedWithNewsShow: true` so a curator knows the chooser applies. Search results state their type (podcast or show) through `contentKind` and the new organisation field.

## Old links, short links and tweets (Jon's rule (3))

Principle: **no old URL and no posted link stops working, and nothing is deleted**.

1. **KV redirects (the website reads them).** Attach writes one redirect for the podcast hub, key = the bare podcast name (the existing podcast redirect key space), value `news/{org}/{name}`. A podcast name cannot contain `/`, so a value with `/` is unambiguous against today's bare-name values. The website's **`/podcast/` branch** of `renamedSeriesRedirect` (`kv-redirect.ts`) must be extended, not `movedToNews` (that regex is used only for `tv/` keys and re-prefixes the TV id): today it builds `/podcast/` + the value, which would give `/podcast/news/...`. The new case matches a value of the form `news/{org}/{name}` and sends `/podcast/{name}` to `/news/{org}/{name}` and `/podcast/{name}/{id}` to `/news/{org}/{name}/{id}` with the **same unprefixed short id**, query kept. A new `CatalogueRedirectKind` (analogous to `TvShowToNewsShow`) builds it, with the same loop guard on the value (refused when `news/{org}/{name}` is already a redirect source).
2. **Earlier renames are repointed in the same step.** A podcast renamed earlier has keys `A -> B` (bare). Attach repoints every key whose bare value is the old name to the nested value in one KV pass, exactly as `RepointTvRedirects` does for TV (#1774), so `/podcast/A`, `/podcast/A/{id}`, `/podcast/B`, `/podcast/B/{id}` are all one hop. The KV `GetAll` page limit and the 10,000-pair bulk cap are inherited limits (stated in `docs/news-show-rename.md`).
3. **Short links (what tweets and posts carry).** The shortener key is the episode GUID in base64 and **never changes** (`Write` leaves an existing key alone; the key does not contain the podcast name). Every posted short link therefore keeps resolving. Attach then repoints each episode's key at the nested path via the existing `Redirect(podcastEpisode, sitePath)` shape (value `/news/{org}/{name}/{shortId}`), so a click is one hop, not short link then 301 then page. **Jon's 19 Dec direction settles that short links are re-pointed**; what stays open is only the mechanics (Decision 3). `IShortnerService.Redirect` writes one key per call, so the slice adds a bulk, resumable, idempotent path (one KV write per episode; the bulk call is bounded by the KV cap, so large podcasts go in batches). Detach restores the default value (`Restore`, which uses `ShortnerEpisodePath`).
4. **Posted state.** Episodes are not moved, so posted / tweeted / Bluesky flags and ids stay exactly as they are (#1898, `PostStateCarry` is not needed because no episode row is deleted). A test states: attach and detach never change an episode's post state or id.
5. **Renames (the stored values carry names, so they go stale unless repointed).** The same one-pass repoint that attach uses (`RepointTvRedirects` shape) runs in each rename, so the rule "every old URL is one hop" holds after a rename too:
   - **Attached podcast renamed (A to B, in organisation O).** The existing flat rename key (bare `A` to `B`) is not enough: `/news/O/A[/id]` has no key shape (the website reads only `news/{org}` and `newsshow/{show}` for `/news/...`, and `usableRename` rejects values with `/`). Add a key `newspodcast/{A}` with the bare new name `B`, organisation-independent like `newsshow/`, which the website reads for a non-id second segment alongside `newsshow/` and rewrites in the same single 301 as an organisation rename. It is refused (409) when another podcast already has the old name in any organisation or the key already exists (a podcast name's uniqueness across organisations is unverified, so the guard is global, as for shows). The same step repoints every redirect value `news/O/A` to `news/O/B` and every short-link value `/news/O/A/{id}` to `/news/O/B/{id}` (resumable batches).
   - **Organisation renamed (O to P).** The website already rewrites the organisation segment of a visited `/news/O/...` URL (`news/{old}` key), but the values written at attach contain `O`, so `/podcast/X` would be KV value `news/O/X`, then a second 301 to `/news/P/X`: two hops. The organisation rename therefore also lists the KV once and rewrites every value `news/O/{name}` of an attached podcast to `news/P/{name}` (one bulk write), and repoints each attached podcast's short-link values `/news/O/{name}/{id}` to `/news/P/...` in resumable batches. Until a short-link batch finishes, a click still works in two hops (short link, then the organisation-rename key).
   - **Same-name hazard.** The reader cannot tell from the URL whether a segment is a show or a podcast, so a stale `newsshow/{X}` key would rewrite an attached podcast also named `X`. Guards: attach, rename and show create refuse a podcast name that is a live `newsshow/{name}` or `newspodcast/{name}` source and a show name that is a live `newspodcast/{name}` source (as #1768 / #1787 do for their kinds).
6. **Detach and organisation moves.** Detach removes the attach redirect (a stale one would loop) and writes the reverse redirect `/news/{org}/{name}[/{id}]` to `/podcast/{name}[/{id}]`, loop-guarded, and restores short-link values. Moving to another organisation repoints the previous nested key to the new nested value (one hop, as item 2), and renames of a detached podcast are the existing flat path again.
7. **Social posts** to X and Bluesky keep using the shortener for podcast episodes; no catalogue-playable site link is introduced for them (the two use different filter methods and must not be conflated).
8. **Sitemap.** An attached podcast is listed once, by its nested hub URL; its `/podcast/{name}` entry is dropped (it 301s). A same-name pair lists the `?type=` forms (Decision 4).

## Search and the shortener: `contentKind` and parent facets

- `contentKind` stays `Episode`. No new content kind, no TV-style facet.
- Add a **nullable** `newsOrganisationId` and `newsOrganisationName` to the D1 document, set only for episodes of an attached podcast (the same "null is omitted" convention as `newsShowId`/`newsShowName`). The org page's Podcasts strip and an "in {org}" filter use them. The search `seriesName` / `podcastName` for a podcast episode is left as it is (what the pull projection sets for podcast episodes is unverified here, and this design does not change it).
- **Azure is not changed** (the Free tier index and its data sources are full; adding a filterable field means a schema update that needs Jon's OK). Until `searchPrimaryEngine` is flipped, an Azure result for an attached podcast builds the legacy `/podcast/{name}/{id}` link, which 301s. This is acceptable and avoids Azure work; stated in Decision 6. No production `apihost` cutover or Worker deploy is part of this design.
- Attach and detach must refresh the episode documents' org fields. The D1 drip watches episode `_ts` (verified in `docs/search-platform/sync-and-replication.md`), so the cascade writes the episodes (bumping `_ts`) or pushes directly; **whether a podcast-level change alone reaches the drip is unverified**, so the slice tests it. Search-document creation for a removed organisation is out of scope.

## Migration of In The News, Telegraph and Belfast Telegraph

Nothing is applied by this design. The slice that does it (S8) is dry-run first, then **Jon's OK per batch**, as for #1646.

1. **Read-only preflight (no writes):** for each of the three, list the podcast id, name, episode count, KV redirect keys (by name and as a value), shortener sample values, and the target organisation (id, name, removed flag, same-named show). Stop and report any: missing organisation, name that decodes as a short id, same-named NewsShow, existing redirect source for `news/{org}/{name}`, podcast with `removed`.
2. **Back up first** (a verified CosmosDbDownloader backup of `Podcasts`, `Episodes`, `NewsOrganisations`; the KV namespace listing).
3. **One podcast at a time:** attach, then check the old hub and one old episode 301 once, one short link in one hop, the org hub strip, the sitemap entry, the search document, and that no episode id or shortId changed.
4. **No orphaned shortIds** because ids and short keys never change; the only change is where they point.
5. **Rollback is detach** (restores short-link values, reverses the redirect); no data is deleted at any point.

## Slices (each its own ticket with `Closes`; the order is readers first, writers last, as #1652)

| Slice | Repo | Delivers | Can reach Ready For Review | Needs |
|-------|------|----------|----------------------------|-------|
| S1 | RPP | `Podcast.NewsOrganisationId` / `NewsOrganisationName` (omitted when null), serialization rules and the guard test; no behaviour | alone | none |
| S2 | RPP (Api) | Attach/detach command, validation, org-rename cascade including repoint of redirect and short-link values, podcast-rename path (`newspodcast/` key, repoint), `HasPodcasts` delete guard, `GET newsorganisation/{id}/podcasts`, contracts export | after S1 merges (new member) | S1 |
| S3 | RPP | `CatalogueShortId` nested podcast builders; new redirect kinds (`news/{org}/{name}` value, `newspodcast/`) with loop and same-name guards and repoint of earlier renames; short-link bulk repoint and restore (also used by S2's rename paths); sitemap | after S1; independent of S2 up to the command wiring | S1 |
| S4 | RPP + Api repo | Episode org fields on the D1 document and the cascade refresh on attach/detach; D1 column in the Api repo | after S1 | S1, Jon on Decision 6 |
| S5 | Api repo | Worker page-details and hub resolution for `/news/{org}/{name}[/{id}]`, chooser data; org Podcasts strip data | alone against fixtures (reader); fixtures stand in for the S1 field, so no wait | S1 contract shape only (fixtures) |
| S6 | website | Routes, Podcasts strip, chooser, `kv-redirect.ts` nested-podcast value, canonical links | alone against fixtures (reader); extends the `/podcast/` branch and the `/news/{org}/{x}` reader (`newspodcast/` key) | S5 contract shape only (fixtures) |
| S7 | website | Admin attach/detach UI | after S2 contract | S2 |
| S8 | RPP data | Preflight, backup, one podcast at a time, Jon's OK per batch | not code; a checklist ticket | S1-S6 deployed and Jon's OK |

Landing order: S5/S6 (readers) first, then S1-S4 (writers), then S7, then S8, so there is no window where a generated link 404s. Every PR carries a `BusinessRules` test whose `DisplayName` states its rule (for example: a podcast keeps `contentKind` Episode and its post state when attached; the old hub and short link resolve in one hop; a name already a redirect source is refused; an organisation with podcasts cannot be deleted).

## Decisions for Jon

1. **Approve M1** (a nullable `NewsOrganisationId` on `Podcast`, one organisation per podcast, no membership list, no conversion to NewsShow for audio podcasts)? And confirm that attaching a podcast does not change its kind or move its episodes.
2. **Command shape:** dedicated `POST/DELETE podcast/{id}/newsorganisation` (recommended) or a field on `PATCH podcast/{id}`.
3. **Short-link repoint mechanics** (the repoint itself is settled by your 19 Dec direction): one resumable bulk job per attach, podcast rename and organisation rename, in batches under the KV bulk cap, with a click still resolving in two hops while a batch is unfinished (recommended); or block the command until every short link is rewritten (slower, longer-running command).
4. **Detach and move between organisations:** allowed with reverse redirects (recommended), or attach is one-way for now?
5. **Hub content:** attached podcasts appear only in an org-page Podcasts strip (recommended) or their episodes also join the org's report feed and search facet?
6. **Azure:** keep Azure unchanged, so attached-podcast search results link flat and 301 until the D1 flip (recommended), or approve an Azure index schema update for the org fields?
7. **Same name for a podcast and a show in one organisation** (your rule (4)): P1 chooser (recommended), P2 show wins, or P3 podcast wins.
8. **Names that decode as a short id:** refuse them at attach (recommended) or leave the existing edge?
9. **Sitemap:** list only the canonical nested hub for an attached podcast (recommended)?
10. **Migration of the three podcasts:** confirm one podcast at a time, with a backup and your OK per batch, after the readers (S5, S6) are deployed.
11. **Rename key for an attached podcast:** organisation-independent `newspodcast/{old}` with a global refusal on a clash (recommended: survives an organisation rename, mirrors `newsshow/`), or an organisation-qualified key that every organisation rename must also rewrite.

## Consequences

- One new nullable parent link on `Podcast`, two new D1 fields, two KV redirect shapes and a bulk short-link repoint; no new Cosmos container.
- An attached podcast has two URLs for life (the nested canonical and the flat 301). The flat key is never reused: a later podcast named the same would otherwise be hijacked, so the existing loop guard and create-time refusal of live redirect sources (#1768, #1787) also cover podcast names (a podcast create path check is part of S3).
- Same-name pairs add a lookup and a chooser state to hub resolution.
- Nothing here changes Reddit or Twitter posting, episode language, YouTube channel ownership or any production data.
