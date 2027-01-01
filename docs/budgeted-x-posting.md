# Budgeted X posting: rank eligible items, post the top N within the daily spend (design, #1947)

Status: **approved by Jon, 22 Dec 2026 ("approve all recommendations")**: every recommendation in [Decisions for Jon](#decisions-for-jon) (D1 to D10) is accepted. Implemented: the ranker (#1989, `XPostRanker`), the curator order routes (#1990), the hero read (#1991), the hero reserve (#1993), posting by the saved order (#2032) and the queue read (#2034), the Worker routes (`GET`/`PUT /x-post-order`, `GET /x-post-queue`) and the website `/x-post-order` page (website#818). Sections 1 and 4 record the state before implementation. Nothing here changes Reddit, X request construction or Bluesky behaviour. Written against `origin/main` at `b1c0f2887` (21 Dec 2026). Claims marked **(unverified)** were not confirmed in this repo.

Inputs from Jon (20 Dec 2026, relayed on #1947, binding): budget **$2/day by default, configurable**; "top" is **curator-ordered**; automation rules apply before curator order: (1) a **heroed** item is automatically eligible and prioritised inside the daily budget, (2) curator order next, (3) tie-break / fallback for un-ordered items is OPEN (default proposal: recency), (4) other rules such as parents with `alwaysPromoteAsHero` are OPEN.

## 1. What existed before implementation (verified on origin/main at the time)

| Fact | Where |
| --- | --- |
| The Indexer `Tweet` activity calls `ITweeter.Tweet` once per hourly orchestration; the orchestration timer is `0 3 * * * *` (hourly at :03 UTC) with a `0 8 * * * *` catch-up. | `Cloud/Indexer/Activities/Tweet.cs`, `Cloud/Indexer/Triggers/OrchestrationTrigger.cs`; `activities__RunTweet: 'true'` in `Infrastructure/functions.bicep` |
| A run takes podcast candidates first (`IPodcastEpisodeProvider.GetUntweetedPodcastEpisodes`), then catalogue playables (`ICataloguePlayableSocialPosts.GetUntweeted`) only if the run still has capacity. Within each group the order is **newest release first** (`OrderByDescending(x => x.Episode.ReleaseUtc)`). There is no ranking beyond that. | `Class-Libraries/RedditPodcastPoster.Twitter/Posters/Tweeter.cs`; `RedditPodcastPoster.SocialPosting/Episodes/PodcastEpisodeProvider.cs`, `PodcastEpisodeFilter.cs` |
| `twitter__MaxPosts` is **per run** (prod `2` at the time; #2216 later set it to `1`); `twitter__MaxFailures` prod `5`. Production `twitter__DailyBudgetDollars` is `1.00`, 5 posts per UTC day (#2169; the code default stays 2.00). | `TwitterOptions.cs`; `Infrastructure/functions.bicep` (`twitter__MaxPosts: 2` at the time) |
| The daily guard (#1203, PR #1960) reserves one slot of a persisted per-UTC-day counter before every send in `Tweeter.TryTweet`, releases it when no billed post went out, and stops the run (fail closed) when the day is full or the store is unreadable. | `Tweeter.cs`; [x-daily-spend-guard.md](x-daily-spend-guard.md); `Persistence/Lookups/XDailyPostSpendStore.cs` |
| The window for candidates is `postingCriteria__TweetDays` = **2** days. | `Infrastructure/functions.bicep` |
| This repo can **write** to the Worker hero list (`IApiClient.AppendHeroEpisodes`, used by hero auto-promote when `Podcast.AlwaysPromoteAsHero` is true and the episode is in the 7-day window) but has **no read** of it. | `RedditPodcastPoster.EdgeApi/Clients/IApiClient.cs`; `PodcastServices.Abstractions/Heroes/IHeroEpisodePromoter.cs` |
| There is no stored curator order for X posting. | grep of the repo; none found |

Consequence: with the guard alone, the day's slots go to whatever is newest in the first runs after 00:00 UTC. With prod `MaxPosts` 2 at the time and an hourly run, the production 5-post cap could be spent by the 02:03 UTC run (runs at 00:03 to 02:03, up to 2 posts a run) if candidates existed. #2216 later set `MaxPosts` to 1. Anything better that arrives later in the day, a hero for example, finds the day full. That is the problem ranking and pacing must solve.

## 2. Cost arithmetic (currency: US dollars; unit: URL posts)

Unit price: **$0.20 per URL post**. Source: the #1203 guard defaults, `TwitterOptions.DailyBudgetDollars = 2.00` and `UrlPostCostDollars = 0.20` (`Class-Libraries/RedditPodcastPoster.Twitter/Configuration/TwitterOptions.cs`), giving `DailyUrlPostCap = floor(2.00 / 0.20) = 10`; so 2.00 / 10 = 0.20. Jon's #1947 note states the same ("10 URL posts/day at $0.20"). The link-free price of $0.015 appears only in the #1203 issue text; it is not used by this design and is **unverified** against X's price list. Every X post here carries a URL, so every post is billed at the URL price (`x-daily-spend-guard.md`).

| Quantity | Calculation | Result |
| --- | --- | --- |
| Default daily cap | floor(2.00 / 0.20) | 10 posts per UTC day |
| Default daily spend at the cap | 10 x 0.20 | $2.00 per day |
| Longest-month spend at the cap | 31 x 2.00 | $62.00 (30 days: $60.00) |
| Per-run ceiling today | `MaxPosts` 1 x 0.20 | $0.20 per run |
| Today's ceiling without the guard, if every hourly run found a candidate | 24 runs x 1 post x 0.20 | $4.80 per day (24 posts) |
| Production budget (bicep) | floor(1.00 / 0.20) | 5 posts, $1.00 per UTC day |
| Largest allowed budget | floor(20.00 / 0.20) | 100 posts, $20.00 per day (`DailyBudgetDollarsLimit`) |
| Non-multiple budget | $0.50 -> floor(0.50 / 0.20) | 2 posts; $0.10 of the budget is never spendable |

The 24 runs per day comes from the hourly timer (`0 3 * * * *`); the :08 catch-up only runs when the hourly orchestration did not (not verified to be mutually exclusive in every case, so the $4.80 is an upper bound on the normal cadence, not a measured figure). `docs/post-migration/cost-analysis.md` covers the Azure bill in GBP and has no X figures, so nothing there is reused.

## 3. Design

### 3.1 Principle

Ranking decides **order**; the #1203 guard stays the only thing that decides **whether a post may go out**. The ranker never reserves, counts or skips spend itself, so a bug or an unreadable order cannot raise spend: the worst case is the current newest-first behaviour.

### 3.2 Eligible set (unchanged)

The ranker receives exactly the items the existing providers return today; it does not widen or narrow eligibility.

- Podcast episode: `IPodcastEpisodeFilter.GetMostRecentUntweetedEpisodes` (postable with a YouTube or Spotify URL; a YouTube release-authority podcast needs a YouTube URL only).
- Catalogue playable (TV episode, news report, film): `IPodcastEpisodeFilter.GetMostRecentUntweetedCataloguePlayables` (#1674: **any** watch/listen URL; a YouTube release-authority parent still needs YouTube). The two paths use different filter methods; do not route one through the other ([catalogue-social-posting.md](catalogue-social-posting.md)).
- Holds that still apply: Removed, Ignored, `AwaitingApproval`/`Rejected`, already `Tweeted`, the 2-day window, the YouTube publishing delay, and the Apple-URL hold (#1929: a catalogue playable on an Apple URL needs `Created` and waits up to 6 hours for Spotify when its parent has a Spotify show; verified in `CatalogueSpotifyGrace.cs`, rules in catalogue-social-posting.md). A held item is not eligible, so it is never ranked and never spends a slot; when its hold ends it enters the ranking like any other item.
- Podcast `Removed` is the removal flag, not episode-level `podcastRemoved`.

### 3.3 Rules list (applied in order)

1. **Hero first.** An eligible item that is in the Worker hero list ranks above all others, automatically, with no curator action.
2. **Curator order.** Remaining items that have a stored curator rank, ascending by rank.
3. **Fallback for un-ordered items.** Newest release first (`ReleaseUtc` descending), the same order used today. OPEN: Jon may want another rule.
4. **Final tie-break (deterministic).** Equal on all of the above (same release time): item id ascending, so two runs never disagree about the order. The full key is: hero, curator rank, release time newest first, episode id.

Heroes are ordered among themselves by the same rules 2 to 4 (curator order if present, else newest first). OPEN rules to add later: parents with `alwaysPromoteAsHero` (note: that flag already causes an episode to be appended to the hero list within 7 days of release, so for those items rule 1 may already cover it, once the hero list can be read).

The list is a pure function `rank(eligibleItems, heroIds, curatorOrder) -> ordered items`, with no I/O, so it is covered by `BusinessRules/**` tests whose `DisplayName` states each rule.

### 3.4 Top N within the daily spend

`Tweeter` replaces its two sequential loops (podcasts, then catalogue) with one loop over the ranked union, still bounded by:

- `run.TryReserve()` (per-run `MaxPosts`, `MaxFailures`),
- `IXDailyPostSpendStore.TryReserveAsync` (the daily guard; N = remaining slots = `DailyUrlPostCap` minus the day's counter).

"Top N" is therefore not a separate number: N is whatever the guard and `MaxPosts` leave, and the loop stops at the first refusal exactly as today. This keeps one source of truth for spend. Today's "podcasts before catalogue" rule disappears once items are ranked together (decision D5).

### 3.5 Pacing (the day's slots vs late arrivals)

Greedy posting spends the day early (section 1). Options for Jon (D3): (a) greedy, accept it; (b) reserve the last K slots of the day for heroes (heroes may use any free slot, non-heroes only the first `cap - K`); (c) post only inside configured UTC hours so the curator has time to order. Recommendation: (b) with K a setting, defaulting to 0 (identical to greedy), because it needs one extra counter and no new schedule. Not decided here.

Since #2268 automatic posts are also spread over the UTC day, whatever K is: see [x-daily-spend-guard.md](x-daily-spend-guard.md#spread-over-the-day-2268). The queue read's `fitsTodaysBudget` still forecasts the budget only, not the spacing.

### 3.6 Skipped for budget

A skipped item is simply left untweeted (`Tweeted` false), as the guard already does. It stays eligible until it leaves the 2-day window (`TweetDays`), so unposted items carry over to tomorrow for up to the window and then age out silently. That is the current behaviour and needs no code. Alternatives: a hard drop (mark not-tweetable via `PromotableTweetSkip.ApplyNotTweetable`) or a longer window. This is D4.

## 4. Persisted state (as designed, before implementation)

| State | Where | Day key / lifetime |
| --- | --- | --- |
| Daily URL-post counter | exists: `XDailyPostSpend` `{ day: "yyyy-MM-dd", posts }`, a `LookUps` singleton, etag-guarded | the UTC date from `TimeProvider`; overwritten when the day rolls |
| Hero-reserve counter (only if D3 option b) | **not needed, not added (#1993).** The rule reads only `posts`: a non-hero reserves against `cap - K`, a hero against `cap`. `XDailyPostSpend` is unchanged | n/a |
| Curator order | proposed: one ordered list of item references `{ id, kind, rank }` with `updatedUtc`; a new item in `LookUps` (type `XPostOrder`) or a small container. Not in `XDailyPostSpend`. It is operational state: keep it out of search and decide backup per `CosmosContainerBackupCatalogue` rules | no day key; entries are dropped when the item is tweeted or leaves the window; a stale entry (item missing, tweeted, ineligible) is ignored at read |
| Hero membership | lives in the Worker hero list, **not readable from this repo today** (only `AppendHeroEpisodes`) | read per run |

All date-times are UTC (ISO-8601 with `Z` on the API; UTC-day key from `TimeProvider`, never host-local). No new fields on `Episode`; the order refers to episodes by their existing globally unique id.

Cross-repo: the order UI and the hero read are Api / website / Worker work (companion tickets), not this repo alone.

## 5. Failure and idempotency

- **Idempotent selection.** Ranking depends only on stored state; re-running the same hour yields the same list, and posted items drop out because `Tweeted` is set (post state is carried with the item on attach, `PostStateCarry`).
- **Spend failures unchanged.** Slot release rules (`ReleasesDailySlot`), fail closed on a store error, `SentNotSaved`/timeout keeping the slot: all as in x-daily-spend-guard.md.
- **Order unreadable:** fall back to hero (if readable) then newest first; log a Warning with a stable prefix; do not stop the run (spend is still guarded).
- **Hero list unreadable:** treat as no heroes; log a Warning; do not stop the run.
- **Curator order changes mid-run:** the run uses the snapshot it read; the next run picks up the change.
- **Order write is a command** (CQRS): `PUT`/`POST` answers an empty 202; the UI GETs the order to display it. Last writer wins, no etag.

## 6. The two uncounted tweet paths (#1203 follow-on; D6 decided, #1992)

Decision D6 (Jon, 22 Dec 2026): **exclude the two manual paths from the daily spend and document it now; count them in a separate follow-on ticket.** This section is the documentation. Nothing in this slice changes behaviour: neither path records spend.

The daily spend (`IXDailyPostSpendStore`, [x-daily-spend-guard.md](x-daily-spend-guard.md)) is reserved in exactly one place: `Tweeter.TryTweet` (`Class-Libraries/RedditPodcastPoster.Twitter/Posters/Tweeter.cs`, `TryReserveAsync` line 169, `ReleaseAsync` line 271, send line 212). `TweetPoster.PostTweet` (`Class-Libraries/RedditPodcastPoster.Twitter/Posters/TweetPoster.cs`) takes no spend store and records nothing. Verified on origin/main: `ITweetPoster.PostTweet` has exactly three production callers, one counted and two not.

| Path | Counted? | Call site |
| --- | --- | --- |
| Automatic run: `Tweeter.TryTweet` (Indexer / Poster `tweeter.Tweet(...)`, including `PostProcessor` line 164 `tweeter.Tweet(true)`) | Yes: reserves a slot before the send, releases it when no billed post went out | `Tweeter.cs` line 212 |
| 1. Api curator publish: `EpisodePublishService` when `EpisodePublishRequest.Tweet` is true (`POST /episode/publish` and the kind-scoped `film`, `newsreport`, `tvshowepisode` `/{id}/publish` routes) | **No** | `Cloud/Api/Services/Episodes/EpisodePublishService.cs` line 100 (`tweetPoster.PostTweet`); it does not depend on `IXDailyPostSpendStore` |
| 2. Poster console `PostProcessor` targeted posts: a request naming an episode id (`TweetEpisode` at line 79), or a podcast name / id, which tweets that podcast's most recent untweeted episode (`TweetEpisode` at line 138) | **No** | `Console-Apps/Poster/PostProcessor.cs` lines 79 and 138, both through `TweetEpisode` whose send is line 186 (`tweetPoster.PostTweet`); it does not depend on `IXDailyPostSpendStore` |

The section as first drafted put the `TweetEpisode` send at line 184 (that is the method declaration; the send is line 186). Everything else in the first draft was confirmed. The Poster path with neither an episode id nor a podcast filter calls `tweeter.Tweet(true)` (line 164), which **is** counted.

### Behaviour and budget consequences

- A manual publish (path 1) or targeted Poster tweet (path 2) always sends, whatever the day's count: it is never refused when the budget is spent, and it never reads the store.
- It does not take a slot, so it does not shrink the automatic run's cap. With the default `twitter__DailyBudgetDollars` 2.00 and `twitter__UrlPostCostDollars` 0.20 (10 posts per UTC day), the automatic run can still post 10 and manual posts add to that (production sets the budget to 1.00, 5 posts): **true X spend per day can exceed the budget by 0.20 dollars per manual post** (every post carries a URL and is billed at the Create-with-URL price).
- The excess is bounded by hand: path 1 is a curator action on one item per request, and path 2 is an operator running the console for one item. Neither loops. The backstop for the worst case is the spend cap set in the X developer console.
- The budgeted ranking (sections 3 and 5) is unaffected: it ranks the automatic run's candidates only. A manually published item drops out of automatic selection because `Tweeted` is set (post state is saved by the poster, and carried with the item on attach).
- Every other rule of the manual paths is unchanged (`SentNotSaved` recovery, 402 handling, duplicate handling).

### Follow-on ticket (text; not filed by this slice)

**Title:** Count manual X posts against the daily spend (#1203 / #1947 follow-on)

**Scope:** decide and implement how `EpisodePublishService` (Tweet flag) and `PostProcessor.TweetEpisode` are counted. Options: (a) reserve a slot without ever refusing a manual post (the day's automatic cap shrinks by the manual posts already sent; the count may exceed the cap), or (b) count and refuse once the cap is spent (a curator would get a clear refusal reason). Either could be built by moving the reserve/release into `TweetPoster.PostTweet` so every caller is covered, but that changes the release rules (`ReleasesDailySlot`) and is posting behaviour, so it needs Jon's decision on (a) or (b) first. Must keep `X daily spend guard` log prefixes stable, fail-closed semantics for the automatic run, Reddit, X request construction and Bluesky unchanged.

**Acceptance:** `BusinessRules` tests whose DisplayName states the rule for each path (counted; refused or not at the cap; slot released when no billed post went out); the characterisation tests added with this slice (manual paths do not record spend) are replaced by the new rule; `x-daily-spend-guard.md` and this section updated; D2's N reflects manual posts.

### Characterisation tests (pin today's behaviour)

- `EpisodePublishServiceRules`: a publish with `Tweet` sends through `ITweetPoster` and never touches `IXDailyPostSpendStore`.
- `ManualTweetPathsUncountedRules` (Twitter.Tests): `TweetPoster` (the shared sender both manual paths use) takes no `IXDailyPostSpendStore`; `Tweeter` does.

These pin the exclusion; the follow-on ticket replaces them.


## 7. Bluesky

Bluesky has its own per-run `bluesky__MaxPosts` (5) and flags (`BlueskyPosted`), and the repo has no spend guard for it (`Infrastructure/functions.bicep`); whether Bluesky posts cost anything is **unverified**. Proposal: this design changes nothing for Bluesky (D7). An item skipped on X for budget stays eligible on Bluesky and is posted there on its own flags.

## 8. Slices (separate tickets, created once the design is agreed; each must reach Ready For Review alone)

Per the split rule, no slice depends on another being merged first:

| Slice | Content | Stands alone because |
| --- | --- | --- |
| S1 | Pure ranker `rank(...)` plus `BusinessRules` tests; `Tweeter` consumes it with empty hero and empty curator order, so output equals today's order (apart from the D5 decision). | No inputs required; behaviour-preserving. |
| S2 | **Implemented (#1990).** Curator order persistence plus Api command (202) and query routes, with tests. See [S2 routes](#s2-curator-order-routes-1990). | The Tweeter reads the saved order (#2032). |
| S3 | **Implemented RPP side (#1991).** Hero read: a Worker route (companion cultpodcasts/Api#428) plus `IApiClient.GetHeroEpisodeIds`; `Tweeter` passes heroes to the ranker. See [S3 hero read](#s3-hero-read-1991). | Absent route degrades to "no heroes". |
| S4 | **Implemented (website#818).** Curator ordering UI (website repo). | Needs S2's route; a separate repo ticket that reaches RFR against a stub or after S2 merges. Split further if it cannot. |
| S5 | Manual paths: document the exclusion, or count them (D6). | Independent of the ranker. |
| S6 | **Implemented (#1993).** Optional hero reserve K (D3b). See [S6 hero reserve](#s6-hero-reserve-1993). | Rule only, default K = 0 (no behaviour change); no counter field was needed. |

No slice changes Reddit, Twitter (X) request construction, or Bluesky. This PR itself is docs-only.

## 9. Tests (for the slices)

Each behaviour change ships a `BusinessRules/**` test whose `DisplayName` states the rule: hero before curator order; curator order before recency; recency fallback; deterministic tie-break; eligibility unchanged (podcast vs catalogue filter methods, YouTube release-authority, Apple hold); guard still refuses beyond the cap; unreadable order or heroes do not stop the run; a stale order entry is ignored. Run `pwsh ./scripts/assert-unit-test-guardrails.ps1 -GitChanged` for the slices.

## Decisions for Jon

| # | Decision | Options | Recommendation |
| --- | --- | --- | --- |
| D1 | Ranking signal and weights | Strict rule order (hero > curator > fallback) as relayed, or weighted score | Strict order; no weights, so the result is explainable |
| D2 | Budget / N | $2/day (10 posts) is the default (production sets $1, 5 posts); confirm it stays a setting and whether the cap may exceed $20 | Keep as is |
| D3 | Pacing: the day's slots vs late heroes | (a) greedy, (b) reserve K for heroes, (c) posting hours | (b) with K default 0 |
| D4 | Items skipped for budget | Carry over within the 2-day window (today), hard drop, or longer window | Carry over (no code) |
| D5 | Podcasts-before-catalogue | Keep it, or rank podcasts and catalogue together | Rank together |
| D6 | The two uncounted manual paths | Exclude and document, or count (non-blocking or blocking) | Exclude and document now; ticket the count |
| D7 | Bluesky | Unchanged, or follow the same ranking | Unchanged |
| D8 | Tie-break and fallback for un-ordered items | Recency (proposed), or another rule | Curator rank, then release time newest first, then episode id |
| D9 | Other rules | Include parents with `alwaysPromoteAsHero` as rule 1b, others | Defer until the hero list is readable |
| D10 | Per-day vs rolling budget | Per UTC day (matches the guard), or a rolling 24h | Per UTC day |

## Not verified

- X's current prices (only the repo's $0.20 default and the issue-quoted $0.015 are used).
- Whether the :03 and :08 orchestration triggers can both run the Tweet activity in one hour (the $4.80 figure is an upper bound).
- Whether Bluesky posting has any cost.

## S2 curator order routes (#1990)

Stored as one `XPostCuratorOrder` singleton in `LookUps` (`ModelType.XPostCuratorOrder`, fixed id, partition = its id, like `XDailyPostSpend`; no new container, not in search, not `IFileKeyed`). Store: `IXPostCuratorOrderStore` (`Get`, `Replace`). Items are `{ id, kind, rank }` with `updatedUtc`; ranks are the zero-based list position.

| Route | Kind | Scope | Result |
| --- | --- | --- | --- |
| `GET x-post-order` | query | `admin` | `XPostOrderResponse { items: [{ id, kind, rank }], updatedUtc? }`; empty list when nothing is stored |
| `PUT x-post-order` | command | `admin` | empty 202; body `XPostOrderUpdateRequest { items: [{ id, kind }] }`, first item posts first |

Scope is `admin`: the order decides which items spend the daily X budget, matching publish and the discovery schedule (curate-only is refused).

Command rules: at most 100 items (the largest daily cap); a repeated id keeps its first position; every id must be in the current eligible set (the podcast-episode and catalogue-playable sets the Tweeter ranks) with a matching `kind` (`Episode`, `TvShowEpisode`, `Film`, `NewsReport`), else 400 and nothing is stored; an empty list clears the order; a repeat of the same list stores the same order (last writer wins, no etag). Reading rules: a stale entry is ignored by the ranker (`XPostCuratorOrderRanks.ToRanks` skips empty ids and negative ranks, keeps the lowest rank for a repeated id); the Tweeter reads the order through `XPostRankingInputs.GetCuratorRanks` (#2032; see [S3 hero read](#s3-hero-read-1991)). S4 / website#815 (ordering UI) and a Worker route consume these routes.

## Queue read (#2034)

| Route | Kind | Scope | Result |
| --- | --- | --- | --- |
| `GET x-post-queue` | query | `admin` | `XPostQueueResponse { items: [{ id, kind, title, parentName, release, reason, fitsTodaysBudget }] }` in default order |

The default order is what the Tweeter posts when nothing is saved: the same candidate sets, `XPostRanker` with the hero list and no curator order. `reason` is `Hero` or `Release` (newest first). `fitsTodaysBudget` applies the posting run's daily caps (`XPostDailyCaps`, including the hero reserve) to the posts already counted today; as in a run, nothing after the first item that does not fit is marked. It applies to the default order only: with a saved order, posting follows that order, so different items may fit. It is a forecast: per-run `MaxPosts`, skips and later releases are not modelled, and YouTube-delayed items are judged as a run that refreshed YouTube would (the same as `PUT x-post-order`, so every listed id can be saved). The query reserves nothing and writes nothing. Unreadable candidates or day count: 500. Unreadable hero list: no heroes, as in a run. The Worker route and page stay on #2009.

## S3 hero read (#1991)

RPP reads the Worker hero list through `IHeroEpisodeReader` (`PodcastServices.Abstractions/Heroes`), implemented by `EdgeHeroEpisodeReader` over `IApiClient.GetHeroEpisodeIds` (same `api:endpoint`, Auth0 M2M token and HttpClient as `AppendHeroEpisodes`; no new settings. When `entra:Scope` is an `api://` scope, the Functions use their managed identity's Entra token for both, #1918). `XPostRankingInputs` (registered by `AddTwitterServices`, scoped) is the `IXPostRankingInputs` the Tweeter reads: heroes come from the reader, and the curator order comes from the stored `XPostCuratorOrder` (#2032).

**The saved order drives posting (#2032; Jon, 23 Dec 2026).** Heroes rank first whatever position the curator gave them; the saved items follow in saved order; items not in the saved order, including releases made after it was saved, rank behind them, newest first. Saved ids that are no longer eligible are skipped. Nothing saved (or the order cleared), or a failed or slow (10 s) read, means the default ranking. The daily spend guard is unchanged.

**Assumed contract for the Worker route (to be matched by cultpodcasts/Api#428):** `GET {api:endpoint}hero-curation/episodes` (the same path as the existing append `POST`), `Authorization: Bearer <M2M token>`, answering 200 with `{ "episodeIds": ["<episode guid>", ...] }` (the current hero list; order not significant, unknown ids tolerated). `404` is read as "no heroes".

Failure rules (all leave the run going; ranking then has no heroes): no reader registered (a host without `AddEdgeApiClient`, for example the Poster console), a `404`, any other non-success status, a malformed body, or a read slower than 10 seconds all give an empty hero list. Every case except "no reader" and `404` logs a Warning starting `X post ranking`. A hero id that is not among the eligible items is ignored by the ranker, so a hero never widens eligibility. D9 rule 1b (parents with `alwaysPromoteAsHero`) stays deferred.

## S6 hero reserve (#1993)

Setting: `twitter__HeroReserveSlots` (`TwitterOptions.HeroReserveSlots`, an integer, **default 0**, bound with the other `twitter` settings). With K = 0 posting is exactly as before. Nothing sets it in `Infrastructure/functions.bicep`; turning it on is a configuration change for Jon, not part of this slice.

Rule: of the day's `DailyUrlPostCap` slots (5 in production, 1.00 dollars / 0.20 dollars; 10 at the 2.00 default), the last K may only be spent on heroes. `Tweeter` asks the daily store to reserve against `DailyUrlPostCap` for a hero (an item in the hero list the ranker already received) and against `DailyUrlPostCap - K` for any other item. Because heroes rank first, the first refused non-hero ends the run; the item stays untweeted and carries over within the window (D4). No second counter is stored: the persisted `posts` count is enough, so `XDailyPostSpend`, `ModelType` and the container are unchanged (the earlier "counter field" idea in section 4 was not required by the rule).

Logging (stable prefix `X post budget`): Warning (the hosts drop anything lower from this category) when a non-hero is stopped at the reserve line (or the day is full; with K > 0 this replaces the `X daily spend guard` Warning for non-heroes, so a full day is still visible through the hero path and the next run); Warning once per run when K is negative, which is then treated as 0. K at or above the cap leaves only heroes posting. Hero identity is the existing hero list only: eligibility is not widened and D9 rule 1b stays deferred.

With K > 0 and an empty hero list (no heroes in the list, the list unreadable, or no hero among the eligible items), no item can use the reserved slots, so K slots per day go unused. This is the cost of the reserve; leave K at 0 unless heroes are reliably readable.
