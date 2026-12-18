# Mobile-version titles (📱) are never indexed

**Policy (Jon, 18 Dec 2026):** an episode whose YouTube title carries the 📱 (U+1F4F1) mobile-version indicator must
never be indexed or ingested. Some channels upload each episode twice, the second copy titled
"... 📱"; it is the lower-quality duplicate. Example: *The Kids From "It" Podcast* "The Right Wing War on Christmas"
(`8J9CBlDxo7Y`) and "... Christmas 📱" (`F9BDbjGjY9o`), two distinct YouTube videos released in the same second.

## Rule

`MobileVersionTitle.IsMobileVersion(string? title)` (`RedditPodcastPoster.Models.Episodes`) is the only predicate. It is
true when the title contains U+1F4F1 anywhere (trailing, leading or inside). Variation selectors (U+FE0F), zero-width
joiners and whitespace do not matter because the code point itself is matched. Other emoji (for example 🎬) do not match.

## Where it applies

- `EpisodeProvider.GetEpisodes` drops every discovered episode whose title is a mobile version, after the
  `FoundEpisodeFilter` step. Every index and discovery path for an existing parent goes through it (YouTube
  playlist/channel including additional channels, Spotify, Apple, and catalogue parents), so a 📱 item is not added even
  when no plain twin exists. Each drop logs a Warning with the stable prefix `Mobile-version title excluded:`.
- `YouTubeEpisodeProvider` is deliberately not changed: its per-video skip would also affect enrichment of existing episodes
  and the thumbnail saving is small.
- `YouTubeCandidatePreference` is unchanged ([doc](youtube-candidate-preference.md)): enrichment still prefers the plain upload.

## Not covered (follow-up, needs Jon's decision)

Submit URL, staged commit and discovery-result building (`UrlSubmission` `PodcastProcessor` / `EpisodeFactory`,
`EnrichedEpisodeResultAdapter`, `EpisodeResultsEnricher`) do not go through `EpisodeProvider`. Existing 📱 items already in
the catalogue stay until the data cleanup (#1890).
