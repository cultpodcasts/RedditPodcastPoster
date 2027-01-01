# RedditPodcastPoster.EpisodeLookup — the episode lookup clearing-house

**This project is shared by many use cases.** Every Spotify and Apple *single-episode* lookup in the system
goes through it. If you change it or fix a bug in it, think about **every** use case below, and **write a
business-rules test first** (in `RedditPodcastPoster.EpisodeLookup.BusinessRules.Tests`, plus a cross-platform case in
`PodcastServices.CatalogueContract.Tests` when the platforms are involved).

## Use cases (callers)

| Use case (`EpisodeLookupFlow`) | Entry point | Callers |
|---|---|---|
| `Index` | `EpisodeLookupUseCases.ForIndex` | `PodcastUpdater.Update`: Cloud Indexer, Api `PodcastIndexService`, Index CLI. No show id → skip (`stage='skipped-no-show'`, no title search). Small-show full read is time-budgeted with title-search fallback (same as other flows). Miss memory (#1558): unchanged catalogue fingerprint → `stage='skipped-unchanged'` (Submit/Discovery/Enrich never skip) |
| `Submit` (default) | `EpisodeLookupUseCases.ForSubmit` / unmarked context | URL submission (`UrlSubmission` `PodcastService`), `SpotifyUrlCategoriser`, `AppleUrlCategoriser`, ImageUpdater |
| `Discovery` | `EpisodeLookupUseCases.ForDiscovery` | Discovery `SpotifyEnricher`, `AppleEnricher` |
| `Enrich` | `EpisodeLookupUseCases.ForEnrich` | `EnrichExistingEpisodesFromPodcastServices` CLI |

`EpisodeLookupFlow` and `CatalogueLookup` (the lookup input) live in `RedditPodcastPoster.Episodes`
(`Matching/Candidates`), next to the shared matcher, because `IndexingContext` and the matcher need them.

Platform adapters stay thin: `SpotifyEpisodeResolver` and `AppleEpisodeResolver` only implement
`ICatalogueCandidateSource<T>` (fetch a newest-first page, search by title, probe the show size, map to `Episode`).
They contain no strategy logic.

## Does a known id still exist (#1935)

`ICatalogueExistenceCheck` (`Existence/`) asks one platform whether it still has an episode id. It is a separate use
case from the lookups above and shares none of their strategy: **one guarded fetch, no show walk, no title search, no
classification, no write**, so it can never answer with a different episode. It has no `EpisodeLookupFlow` and no chain.

| Answer | Meaning |
|---|---|
| `Found` | The catalogue returned the episode (Spotify: whether or not it is playable) |
| `NotFound` | Spotify: 404 / non-existing id in the app's market. Apple: 404 from amp-api in the US storefront |
| `Error` | Timeout, exception, other status, empty or unreadable answer. Never evidence of removal |
| `RateLimited` | Refused for rate; the caller stops asking |

Sources: `SpotifyEpisodeExistenceSource`, `AppleEpisodeExistenceSource`. Register with `AddCatalogueExistenceCheck()`
plus `AddSpotifyEpisodeExistence()` / `AddAppleEpisodeExistence()`. Caller today: the RemovedContentReport console.
Tests: `CatalogueExistenceCheckRules` and a source rules class in each platform's test project.

## How a lookup runs

1. Known episode id → fetched directly by the resolver (a stale id falls through).
2. `CatalogueLookupExecutor` gets the show size: the podcast's `spotifyEpisodeCount` / `appleEpisodeCount`,
   or one cheap probe (Spotify `Paging.Total` on page 0; Apple iTunes `trackCount`).
3. `EpisodeLookupPlanner` picks the chain: no show id → nothing in `Index` (logged `plan='none'`,
   `stage='skipped-no-show'`, no API call), title search in every other use case; known small show (≤ `FullShowReadMaxEpisodes`)
   → full read within `FullShowReadBudget` then a title search unless the read completed (including `Index` enrich);
   otherwise the chain declared in **`Planning/EpisodeLookupChains.cs`** for (use case, release age).
4. The executor runs the steps (pages read once and reused, ids tried once, each read bounded by date and/or cap)
   and logs one line per lookup:
   `Catalogue episode lookup: platform=… flow=… plan=… stage=… show-episodes=… pages-read=… candidates=… classified=… classify-ms=…`
   (`stage` is the strategy that found the episode, `miss`, `skipped-no-show`, or `skipped-unchanged`; `candidates` is what the executor handed
   the subject classifier, summed over steps; `classified` is how many were handed to subject/guest classification — when enriching a YouTube-discovered episode, only candidates inside the submit match band of the lookup's release (`EpisodeReleaseTolerance.GetSubmitMatchBand`; every candidate when the lookup is undated; #1865: classification is ~400 ms each), none otherwise; the classifier may serve some from its per-scope memo;
   `classify-ms` is the time spent inside `ClassifyAsync`, measured with the injected `TimeProvider`, and includes the
   ignore-list lookup for `classified=0` lookups; the line is not logged if the classifier throws).
   The three trailing fields are the measure for #1557: they show how much of a slow `enrich` is classification.
   Index miss memory (#1558) records/clears rows on the `EpisodeLookupMisses` Cosmos document (id = podcast Guid)
   via scoped `ICatalogueLookupMisses` (fingerprint = newest page-0 id + show total; retry window
   `missMemory.missRetryAfter`, default 24 h). `PodcastUpdater` upserts or deletes that document separately from
   the podcast save.
5. **Submit step timing (#1865).** `SlowStepTimer` (`PodcastServices.Abstractions`) wraps each awaited submit step
   (`catalogue-owner-check`, `podcast-lookup`, `owner-route`, `parent-lookup`, `parent-submit`, `categorise`, `episodes-load`, `youtube-resolve-url`, `youtube-video-details`,
   `youtube-channel`, `youtube-load-match-candidates`, `youtube-find-matching-video`, `spotify-match-other-service`,
   `apple-match-other-service`, `process-categorised-item`, …) and logs a Warning only when a step takes at least 2 s:
   `Submit step slow: step='…' elapsed-ms=… threshold-ms=…`. Fast steps log nothing.
6. Every HTTP call is wrapped by `CatalogueRequestGuard` (`RequestTimeout`, default 10 s); when it fires it logs
   `Catalogue request timeout guard fired:` and the lookup moves on (clean miss, never an exception).

## Spotify non-playable (free-episode) filtering (#1795)

Spotify marks an episode `is_playable=false` with a `restrictions.reason`. Catalogue lookups drop non-playable
episodes in two places (`SpotifyPodcastEpisodesProvider.TakeFreeEpisodes` for show-listing items, and
`SpotifyEpisodeResolver.TakeIfFree` for the hydrated match), with this rule:

| `restrictions.reason` | Outcome |
|---|---|
| `market` | **Kept**, logged at Warning with the stable prefix `Spotify episode returned despite market:`. Age-restricted (18+) episodes are returned this way when no user token is supplied, and the show itself lists them. |
| `payment_required`, any other reason, or no restrictions | Dropped, logged via `SpotifyNonPlayableSkipLogger.Log` as before. |

The drop happens after pagination, so keeping more items does not change page-size maths, `expensiveQueryFound`, the
`SkipExpensive*` flags or cold-start caps (see `docs/catalogue-pagination.md`). Accepted risk: an episode that is
genuinely unavailable in the configured market is now also accepted. Apple and YouTube have no equivalent filter.
The Indexer path admits them too: `EpisodeProvider` -> `SpotifyEpisodeRetrievalHandler` -> `SpotifyEpisodeProvider` (which re-filters with
`SpotifyNonPlayableSkipLogger.IsKeptDespiteMarket`, no second log) -> `SpotifyPodcastEpisodesProvider`. Submit/enrich/resolver use the resolver
and enrichers above. `SpotifySearcher` (title/discovery search) still drops every non-playable episode, by design unchanged.

## Apple show resolution on submit (#1980)

Before an Apple episode lookup, `AppleUrlCategoriser.Resolve` finds the Apple **show**: the stored `AppleId` first, else a
name search by the stored podcast name (a YouTube-first podcast's name is often the channel title). When that finds no show
and the source show name (for a Spotify submit, the Spotify show name) differs from the stored name, it retries once by the
source show name and publisher, logged at Information with the prefix `Apple show lookup retry:`. A show found this way
gives `podcast.AppleId` only once one of its episodes matches: `EpisodeEnricher` sets the id and marks the podcast
enriched, so it is saved. Title and release gates apply unchanged. A podcast with a stored `AppleId` is never retried. The Warning `Could not find podcast with name`
fires only if the retry also finds nothing.

## Late YouTube upload of a numbered audio episode (#1806)

The lookups above resolve Spotify and Apple items. Matching an incoming **YouTube video** to a stored **audio episode**
that has no YouTube id is a separate decision (`EpisodePlatformMatcher` for the indexer, `EpisodeHelper.IsMatchingEpisode`
for submit, discovery accept and staged commit). When the video is uploaded weeks or months after the audio, no release
window can hold, so `LateYouTubeUploadMatch` accepts the pair on a shared `Episode N` marker, the same title stem
(podcast name and marker removed) and a duration inside the YouTube-audio band. It is `Heuristic`, so the merge scorer
still guards it, and it only runs for a YouTube video enriching stored audio: Spotify/Apple lookups, the catalogue
matcher and the enrichers are unchanged. Rule, guards, audit and limits: [docs/late-youtube-upload-matching.md](../../docs/late-youtube-upload-matching.md).

## Two clues for any late upload (#2298)

The index merge also joins an upload published long after its episode, in either direction, when two of length, episode
number, title and description opening agree (`LatePublicationCorpus`). It is not used by these lookups or by URL submit.
Rule and limits: [docs/late-youtube-upload-matching.md](../../docs/late-youtube-upload-matching.md#two-clues-for-any-late-upload-2298).

## How to adjust it

| Change | Where | Test to add first |
|---|---|---|
| A threshold, cap or timeout | `episodeLookup` config section / `Planning/EpisodeLookupOptions.cs` defaults (validated at startup) | `EpisodeLookupOptionsTests` + planner case |
| Reorder or add a strategy in a use case | one row in `Planning/EpisodeLookupChains.cs` | `EpisodeLookupPlannerRules.Plan_matrix` row |
| A new strategy | `CatalogueLookupStrategy` + `EpisodeLookupPlanner.ToStep` + executor | planner + executor rules + contract case |
| A new use case | `EpisodeLookupFlow` value, `EpisodeLookupUseCases.ForX`, rows in `EpisodeLookupChains`, call it from the caller | `Every_flow_declares_its_chains` (fails until rows exist) + matrix rows + caller rule |
| A new platform | `CataloguePlatforms`, a walk cap in options, an `ICatalogueCandidateSource` adapter | contract tests for the new platform |

Options (`episodeLookup`): `FullShowReadMaxEpisodes` 200, `FullShowReadMaxPages` 20, `RecentWindow` 14 d, `IndexMaxPages` 20,
`SpotifyBoundedWalkPages` 4, `AppleBoundedWalkPages` 5, `RequestTimeout` 10 s, `FullShowReadBudget` 20 s (all flows,
including Index enrich — without it, Index walks of ~135–179 episode shows hit the hourly podcast 60 s backstop),
`missMemory.missMemoryEnabled` true, `missMemory.missRetryAfter` 24 h.
Show pages, candidate subjects and Index miss mutations are scoped, so one apply/submit batch reads and classifies a show once
(submission `4a7d8838`, see `docs/catalogue-pagination.md`).

Use the App Insights `Catalogue episode lookup:` lines (group by `flow`, `stage`, `pages-read`) to tune with data.
Function apps cap `RedditPodcastPoster` at Warning, so these Information lines need the
`RedditPodcastPoster.EpisodeLookup` = Information override in `Cloud/Azure/ApplicationLogLevels.cs` and in every
host's `host.json` (pinned by `FunctionHost.Tests` `EpisodeLookupLogLevelRules`). A new function app that calls
`AddEpisodeLookup` needs the same `host.json` entry and a row in that test. CLIs log at Information by default.
KQL: [`docs/indexing-app-insights-queries.md`](../../docs/indexing-app-insights-queries.md) §11.

More background: [`docs/catalogue-pagination.md`](../../docs/catalogue-pagination.md) ("Episode lookup planner").
