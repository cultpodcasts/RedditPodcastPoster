# Catalogue social posting eligibility (X and Bluesky)

TV episodes, news reports and films are posted to X and Bluesky by the same Tweet and Bluesky indexer activities as podcast episodes, after the podcast episodes and inside the same max-posts / failure budget (`twitter__MaxPosts`, Bluesky `MaxPosts`). Candidates come from `CataloguePlayableSocialPosts` (`GetUntweeted`, `GetBlueskyReady`) and are filtered by `PodcastEpisodeFilter`.

## Rule (#1674)

| Item | Postable when |
| --- | --- |
| Podcast episode | Unchanged: a YouTube or Spotify URL; for a YouTube release-authority podcast, a YouTube URL only. |
| TV episode, news report, film | It has **any** watch/listen URL (`EpisodeServicePresence.TryGetPreferredSocialPostUrl`: YouTube, Spotify, Apple, Netflix, HBO Max, Discovery+, iPlayer and so on). |

A streaming-only item (for example HBO Max and Discovery+ only) is therefore posted. The post carries the preferred watch URL (`StreamingServiceCatalog.ImageCoalesceOrder`, then any other service) and always the CultPodcasts page link (`CataloguePlayableSiteLink`: `/tv`, `/news`, `/film`). That page link is not a watch/listen URL, so an item with no service URL at all is still not posted.

The catalogue path uses `IPodcastEpisodeFilter.GetMostRecentUntweetedCataloguePlayables` and `GetMostRecentBlueskyReadyCataloguePlayables`. The podcast methods are unchanged.

## Holds that still apply to every item

- Removed, Ignored, held for approval (`AwaitingApproval`, `Rejected`).
- Already tweeted (`Tweeted`) for X, already Bluesky-posted (`BlueskyPosted`) for Bluesky.
- The days window (`PostingCriteria.TweetDays` / `BlueSkyDays`).
- YouTube publishing delay (`IsDelayedYouTubePublishing`).
- Podcast episodes go first; catalogue items only use the budget the podcasts left.

## Cost

Each URL post costs about $0.20 on X. Widening eligibility does not change the shared max-posts budget; see #1203 for the X cost work. X still signs with OAuth 1.0a (`TwitterAuthMode.OAuth1`).

Tests: `CatalogueSocialPostRules` (Reddit.Tests) and `PodcastEpisodeFilterRules` (PodcastServices.Tests), `BusinessRules/**`.
