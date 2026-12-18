# Mobile-version titles (📱) are never indexed

**Policy (Jon, 18 Dec 2026):** an episode whose YouTube title carries the 📱 (U+1F4F1) mobile-version indicator must
never be indexed or ingested. Some channels upload each episode twice, the second copy titled
"... 📱"; it is the lower-quality duplicate. Example: *The Kids From "It" Podcast* "The Right Wing War on Christmas"
(`8J9CBlDxo7Y`) and "... Christmas 📱" (`F9BDbjGjY9o`), two distinct YouTube videos released in the same second.

## Rule

`MobileVersionTitle.IsMobileVersion(string? title)` (`RedditPodcastPoster.Models.Episodes`) is the only predicate. It is
true when the title contains U+1F4F1 anywhere (trailing, leading or inside). Variation selectors (U+FE0F), zero-width
joiners and whitespace do not matter because the code point itself is matched. Other emoji (for example 🎬) do not match.
The rule is applied to the title from any service (YouTube, Spotify, Apple) alike; it stays "anywhere in the title" unless Jon narrows it.

## Where it applies

| Path | Rule | Outcome |
| --- | --- | --- |
| Index and discovery of an existing parent (`EpisodeProvider.GetEpisodes`, after `FoundEpisodeFilter`) | A discovered episode whose title is a mobile version is dropped, even when no plain twin exists. Covers YouTube (playlist, channel, additional channels), Spotify and Apple titles, for every parent kind (podcasts and, through `CatalogueParentsUpdater`, TV shows and news organisations). A re-seen 📱 episode that a stored episode already holds (same service id or same title) is **kept** so the stored one still gets platform-id fill-in from the merge; it is not added and the stored episode is never removed. | Information (not Warning: a dropped video is never stored, so it is rediscovered and logged every hourly run) with the stable prefix `Mobile-version title excluded:`; nothing is stored. |
| Curator discovery list (`DiscoveryResultsService.Get`) | A discovery result whose `episodeName` is a mobile version is hidden, with or without `includeHidden`. Filtered before the deduplicator, so a plain twin of the same release survives. | Not listed, not counted as auto-hidden, nothing written. |
| Submit URL, staged commit and discovery submit: **create path only** (`CategorisedItemProcessor` asks `PodcastProcessor.RefuseMobileVersionCreate` first, before the language gate, language probe and service-link-conflict gate, when no stored episode matches; and refuses first when the item would create a new podcast). Probe mode reports the refusal. | The authority item's title (the one `EpisodeFactory` would store) is a mobile version. | `SubmitResult.Rejected` with a message. Submit URL answers **400** `{ rejected, message }`; a staged commit's plan-only submit is refused, so the commit outcome is `Rejected` (422) and the item returns to Staged; a discovery submit reports the message as its item refusal. Nothing is planned, saved or applied. Warning prefix `Mobile-version title refused:`. |

When the podcast already stores the plain-titled twin (same title once 📱, variation selectors and whitespace are removed,
case-insensitive), the refusal message names its title and episode id. `YouTubeCandidatePreference` still prefers the
plain upload when enriching ([doc](youtube-candidate-preference.md)).

A submit that **matches a stored episode** is not refused, so re-submitting a stored 📱 episode (for example JOREM)
still enriches it. The rule never edits or removes a stored episode.

## What is NOT done (Jon, 18 Dec 2026: title rule only)

- No exception list, curator override, config or `LookUps` item. A landscape episode with a decorative 📱 in its title
  is excluded on new indexing like any other; already-indexed ones stay.
- No aspect-ratio detection, probe, retry, cache or watch-page scraping (scraping was rejected).
- Already-indexed episodes are untouched: JOREM (`c5b96477-956d-42cb-977b-fe7c7df7cb35`, YouTube `7TCbzvEoTp8`) stays.
  The D1 search store holds about 23 existing 📱 `Episode` rows that this change does **not** remove; that cleanup is #1890.
- **Index-side gating covers every parent kind; submit-side gating covers podcast episodes only** (ticket scope). A 📱 TV
  episode or news report is dropped by the indexer but would still be created by a submit through `CatalogueKindSubmitter` /
  `CatalogueParentSubmitter`; a follow-up is needed if Jon wants those kinds gated on submit.
- `YouTubeEpisodeProvider` is deliberately not changed: its per-video skip would also affect enrichment of existing episodes.
- The discovery info summary (`PublishUnprocessedSummaryAsync`) counts are not adjusted for hidden 📱 results.
