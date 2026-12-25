# Catalogue social posting eligibility (X and Bluesky)

TV episodes, news reports and films are posted to X and Bluesky by the same Tweet and Bluesky indexer activities as podcast episodes (Bluesky posts them after the podcast episodes; X ranks them together with podcast episodes, [budgeted-x-posting.md](budgeted-x-posting.md) D5) and inside the same max-posts / failure budget (`twitter__MaxPosts`, Bluesky `MaxPosts`). Candidates come from `CataloguePlayableSocialPosts` (`GetUntweeted`, `GetBlueskyReady`) and are filtered by `PodcastEpisodeFilter`.

## Rule (#1674)

| Item | Postable when |
| --- | --- |
| Podcast episode | Unchanged: a YouTube or Spotify URL; for a YouTube release-authority podcast, a YouTube URL only. |
| TV episode, news report, film | It has **any** watch/listen URL (`EpisodeServicePresence.TryGetPreferredSocialPostUrl`: YouTube, Spotify, Apple, Netflix, HBO Max, Discovery+, iPlayer and so on). A parent whose release authority is YouTube still needs a **YouTube** URL, as for podcasts. |

A streaming-only item (for example HBO Max and Discovery+ only) is therefore posted. The post carries the preferred watch URL (`StreamingServiceCatalog.ImageCoalesceOrder`, then any other service) and always the CultPodcasts page link (`CataloguePlayableSiteLink`: `/tv`, `/news`, `/film`). That page link is not a watch/listen URL, so an item with no service URL at all is still not posted.

The catalogue path uses `IPodcastEpisodeFilter.GetMostRecentUntweetedCataloguePlayables` and `GetMostRecentBlueskyReadyCataloguePlayables`. The podcast methods are unchanged.

## Apple-URL posts need `Created` and wait up to 6 hours for Spotify (#1929)

**This narrows #1674 / #1809 for legacy rows.** A catalogue playable (TV episode, news report, film) is posted on its **Apple URL** to X and Bluesky only when it has `Created`, the UTC create-time stamp (`Playable.Created`, `Film.Created`; JSON `created`; null on every row created before the stamp existed). A catalogue playable **without `Created` is never posted on its Apple URL**: it posts only if it has a YouTube or Spotify URL (or a non-Apple streaming URL such as HBO Max, when no Apple URL is the preferred one), exactly as before. No backfill of `Created` is run: a backfill would make legacy Apple-only items postable and is a posting-behaviour decision that needs Jon's typed approval and a fresh dump.

The post URL order is YouTube, Spotify, Apple, then other services, so Apple is used only when an item has neither YouTube nor Spotify. For an item **with `Created`** whose post would use an Apple URL:

- its parent has a Spotify show (`Podcast.SpotifyId` on the post projection; a film has none) and the item has no Spotify URL: it is held from X and Bluesky until **`Created` + 6 hours** (`CatalogueSpotifyGrace.Window`), then posted with the Apple URL (a hold is never indefinite). Spotify renders a player in a post and Apple does not;
- its parent has **no** Spotify show: posted at once with Apple (Spotify can never arrive);
- it is already posted on **either** platform (X or Bluesky): never held, so one post does not restart a hold on the other platform;
- an item with a YouTube, Spotify or non-Apple streaming URL is unaffected whether or not it has `Created`; podcast episodes are unchanged (they already need a YouTube or Spotify URL); Reddit and the URL preference are unchanged.

A Spotify error or skip needs no separate flag: it leaves the item with no Spotify URL, so it is held until the 6 hours end and then posts. The hold re-evaluates on every Tweet/Bluesky run, so a Spotify URL found by an enrichment pass inside the window is used on the next run.

**`Created`** is set once, by `CatalogueCreated.Stamp`, on every path that creates a row (indexer `EpisodeMerger`, submit `EpisodeFactory` and `CatalogueKindSubmitter` (so discovery accept and staged commit), `EpisodeServiceLinks.SplitOff`, film create and trailer-attach film create, the AddAudioPodcast and EnrichYouTubeOnlyPodcasts consoles). It is never rewritten by an update, enrichment, merge or attach, and a move between kinds (`CatalogueParentKindMapper`) copies the source's value. It is not exported on a DTO and not written to a search document.

A zero-`Created` item logs with the stable prefix `CatalogueAppleUrlNoCreated`; a held item logs with `CatalogueAppleUrlHeldForSpotify`. Tests: `CatalogueAppleUrlCreatedRules` (PodcastServices.Tests, `BusinessRules/Indexing`), `EpisodeCreatedStampRules` (Episodes.Tests), `EpisodeFactoryCreatedStampRules` and `CatalogueKindSubmitRules` (UrlSubmission.Tests), `FilmCreateServiceRules` and `EpisodeTrailerAttachServiceRules` (FunctionHost.Tests).
## Holds that still apply to every item

- Removed, Ignored, held for approval (`AwaitingApproval`, `Rejected`).
- Already tweeted (`Tweeted`) for X, already Bluesky-posted (`BlueskyPosted`) for Bluesky.
- The days window (`PostingCriteria.TweetDays` / `BlueSkyDays`).
- YouTube publishing delay (`IsDelayedYouTubePublishing`).
- Podcast episodes go first; catalogue items only use the budget the podcasts left.

## Posted state survives an attach (#1898)

Posting eligibility reads the target's own flags (`Tweeted`, `BlueskyPosted`), so a route that deletes a source episode and keeps the item elsewhere must carry the flags with it, or the target looks new inside the 2-day window. `PostStateCarry.Carry` does this in the attach's own write; see [youtube-alternates.md](youtube-alternates.md#social-post-state-goes-with-the-item-1898). Tests: `CatalogueSocialPostRules` (carried TV episode, news report and film are not selected by `GetUntweeted` / `GetBlueskyReady`) and `PodcastEpisodeFilterRules` (podcast episode).

## Cost

Each URL post costs about $0.20 on X. Widening eligibility does not change the shared max-posts budget; see #1203 for the X cost work.

Volume bound on the first run after deploy: candidates are only unposted catalogue items released within `postingCriteria__TweetDays` / `BlueSkyDays` (2 in `Infrastructure/functions.bicep`); Bluesky posts podcasts first, X ranks both together; each Indexer run posts at most `twitter__MaxPosts` (2, about $0.40) to X, and the day at most `twitter__DailyBudgetDollars` / 0.20 URL posts ([x-daily-spend-guard.md](x-daily-spend-guard.md)) and `bluesky__MaxPosts` (5) to Bluesky; posted flags (`TweetPost`, `BlueskyPost`) stop repeats. A service key from a host the catalogue does not know also counts as a watch/listen URL. X still signs with OAuth 1.0a (`TwitterAuthMode.OAuth1`).

Tests: `CatalogueSocialPostRules` (Reddit.Tests) and `PodcastEpisodeFilterRules` (PodcastServices.Tests), `BusinessRules/**`.
