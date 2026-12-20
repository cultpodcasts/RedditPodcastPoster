# Catalogue social posting eligibility (X and Bluesky)

TV episodes, news reports and films are posted to X and Bluesky by the same Tweet and Bluesky indexer activities as podcast episodes, after the podcast episodes and inside the same max-posts / failure budget (`twitter__MaxPosts`, Bluesky `MaxPosts`). Candidates come from `CataloguePlayableSocialPosts` (`GetUntweeted`, `GetBlueskyReady`) and are filtered by `PodcastEpisodeFilter`.

## Rule (#1674)

| Item | Postable when |
| --- | --- |
| Podcast episode | Unchanged: a YouTube or Spotify URL; for a YouTube release-authority podcast, a YouTube URL only. |
| TV episode, news report, film | It has **any** watch/listen URL (`EpisodeServicePresence.TryGetPreferredSocialPostUrl`: YouTube, Spotify, Apple, Netflix, HBO Max, Discovery+, iPlayer and so on). A parent whose release authority is YouTube still needs a **YouTube** URL, as for podcasts. |

A streaming-only item (for example HBO Max and Discovery+ only) is therefore posted. The post carries the preferred watch URL (`StreamingServiceCatalog.ImageCoalesceOrder`, then any other service) and always the CultPodcasts page link (`CataloguePlayableSiteLink`: `/tv`, `/news`, `/film`). That page link is not a watch/listen URL, so an item with no service URL at all is still not posted.

The catalogue path uses `IPodcastEpisodeFilter.GetMostRecentUntweetedCataloguePlayables` and `GetMostRecentBlueskyReadyCataloguePlayables`. The podcast methods are unchanged.

## Apple-URL posts wait up to 6 hours for Spotify (#1929)

The post URL order is YouTube, Spotify, Apple, then other services, so Apple is used only when an item has neither YouTube nor Spotify. Spotify renders a player in a post and Apple does not, so a catalogue playable whose post **would use an Apple URL** is held from X and Bluesky while all of these hold:

- its parent has a Spotify show (`Podcast.SpotifyId` on the post projection; a film has none, so a film is never held);
- the item has no YouTube or Spotify URL (so the preferred URL is Apple; an item with a Spotify, YouTube or non-Apple streaming URL is unaffected);
- now is before **first indexed + 6 hours** (`CatalogueSpotifyGrace.Window`).

After 6 hours with still no Spotify URL it is posted with the Apple URL: a hold is never indefinite. A parent with no Spotify show posts at once with Apple. A Spotify error or skip needs no separate flag: it leaves the item with no Spotify URL, so the item is held until the window ends and then posts. The hold re-evaluates on every Tweet/Bluesky run, so a Spotify URL found by an enrichment pass in the window is used on the next run.

**First indexed** is the stored document's Cosmos `_ts` (`Episode.Timestamp` on the projection; `CatalogueParentKindMapper` copies it). No created/indexed member exists on catalogue playables and none was added. `_ts` is last-write time, so it equals first-indexed until the document is rewritten; a hold therefore also ends **24 hours after release** (`MaxHoldAfterRelease`) so a rewrite cannot extend it indefinitely. This 24 h bound is a deliberate addition beyond the 6 h rule (an item first indexed 1 h ago but released over 24 h ago posts at once with Apple); it is pending Jon's decision on #1929. A zero or absent `_ts` is never held. Podcast episodes are unchanged (they already need a YouTube or Spotify URL).

A held item logs with the stable prefix `CatalogueAppleUrlHeldForSpotify`. Tests: `CatalogueAppleUrlSpotifyGraceRules` (PodcastServices.Tests, `BusinessRules/Indexing`).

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

Volume bound on the first run after deploy: candidates are only unposted catalogue items released within `postingCriteria__TweetDays` / `BlueSkyDays` (2 in `Infrastructure/functions.bicep`); podcasts go first; each Indexer run posts at most `twitter__MaxPosts` (2, about $0.40) to X and `bluesky__MaxPosts` (5) to Bluesky; posted flags (`TweetPost`, `BlueskyPost`) stop repeats. A service key from a host the catalogue does not know also counts as a watch/listen URL. X still signs with OAuth 1.0a (`TwitterAuthMode.OAuth1`).

Tests: `CatalogueSocialPostRules` (Reddit.Tests) and `PodcastEpisodeFilterRules` (PodcastServices.Tests), `BusinessRules/**`.
