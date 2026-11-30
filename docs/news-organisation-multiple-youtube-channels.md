# News organisation: more than one YouTube channel (#1370)

A news organisation can own more than one YouTube channel, and each channel can optionally be scoped to one of its
own playlists. The main channel stays in `indexing.youTubeChannelId` (with its optional `indexing.youTubePlaylistId`).
Extra channels are a property of the news organisation itself, `additionalYouTubeChannels` (`NewsOrganisation.AdditionalYouTubeChannels`),
beside `indexing` on the document. They are **not** on the shared `indexing` block (`CatalogueIndexingSource`), which TV
shows also use: TV shows have no such field (a stray one on a stored TV show is neither read nor written back). Podcasts
have the same shape on `Podcast.AdditionalYouTubeChannels` (#1615) — see that ticket / `PodcastUpdater`.

```json
"indexing": {
  "youTubeChannelId": "UC…main",
  "youTubePlaylistId": "PL…optional, scopes the main channel only"
},
"additionalYouTubeChannels": [
  { "youTubeChannelId": "UC…archive" },
  { "youTubeChannelId": "UC…clips", "youTubePlaylistId": "PL…optional, owned by UC…clips",
    "youTubePlaylistQueryIsExpensive": true, "youTubeChannelSearchForbidden": true }
]
```

`youTubePlaylistQueryIsExpensive` and `youTubeChannelSearchForbidden` on an entry are indexer-owned, as the same flags
on the main channel are. The curator API never sets them.

## Rules

- **Per-channel playlist.** An entry without `youTubePlaylistId` is claimed **channel-wide**. An entry with one is
  scoped to that playlist on that channel only. The main `youTubePlaylistId` never scopes an additional channel, and an
  additional channel's playlist never scopes the main channel. Shared code reads a parent's channels through
  `CatalogueParentYouTubeChannels.Of(newsOrganisation | tvShow | podcast)` (`All()`, `Holds`, `PlaylistIdOn(channelId)`,
  `ClaimsChannelWide`); news and podcast overloads include additional channels, TV does not.
- **Stored normalised.** Ids are trimmed, an entry with a blank channel id is dropped, a repeated channel keeps its
  first entry, and an empty list is not stored (the field is omitted from the document, so a document without it is an
  organisation with one channel).
- **Only the news organisation PATCH sets it** (`PATCH /newsorganisation/{id}`):
  - `additionalYouTubeChannels: [{ "youTubeChannelId": "UC…", "youTubePlaylistId": "PL…" | null }]`, or
  - the older `additionalYouTubeChannelIds: ["UC…"]` (ids only, so it cannot set or clear a
    playlist: a channel that is already stored keeps its playlist and flags, a new id is stored channel-wide, and an id
    left out is removed). Only `additionalYouTubeChannels` sets or clears a playlist.

  Omitted or `null` leaves the list unchanged, a list replaces it, and `[]` clears it. Sending both fields is refused.
  A channel that stays keeps its indexer flags (`youTubePlaylistQueryIsExpensive` only while its playlist is unchanged).
- **GET** returns `additionalYouTubeChannels: [{ youTubeChannelId, youTubePlaylistId | null }]` and, for older clients,
  `additionalYouTubeChannelIds` (the same channel ids, in order).
- **Validation (400).**
  - `invalidAdditionalYouTubeChannelId`: an id that is not `^UC[A-Za-z0-9_-]{22}$`, an entry with a playlist but no
    channel id, the same channel listed twice with different playlists, or both body fields sent.
  - `additionalYouTubeChannelIsMainChannel`: an id equal to the organisation's main channel (after the PATCH).
  - A new or changed playlist must belong to its channel (one `playlists.list` call; an unchanged playlist costs no
    quota), with the main-channel playlist codes: `youTubePlaylistIdInvalid`, `youTubePlaylistNotFound`,
    `youTubePlaylistChannelMismatch`. A lookup that fails is **503** `youTubePlaylistLookupFailed`.
- **Uniqueness (409).** An additional channel conflicts like a main channel, whatever playlist scopes it: with another
  news organisation's main or additional channel, a TV show's (main) channel, and a channel-wide podcast. A playlist-scoped
  podcast on the same channel is allowed (submission routes by playlist membership). Setting a main
  `youTubeChannelId` that another organisation holds as an additional channel is refused the same way.
- **Channel-wide claim (400 `channelWideYouTubeConflict`).** A channel-wide additional channel is refused when a
  podcast, TV show or news organisation already claims the same channel channel-wide, the same as for two channel-wide
  main channels. A playlist-scoped additional channel makes no channel-wide claim. This check runs before uniqueness.

## Where it is honoured

| Path | Behaviour |
| --- | --- |
| Hourly indexer (`CatalogueParentsUpdater`) | News organisations only (a TV show is indexed on its main channel alone). After the main channel, each additional channel is read as its own YouTube-only transient podcast: channel-wide, or through its playlist (owner = that channel). New videos are saved as `NewsReport`s under the organisation, de-duplicated by YouTube id. Sibling-podcast playlist exclusion runs per channel-wide channel and must see playlist-scoped podcast **additional** holdings on that channel (`HoldsYouTubeChannel` + `PlaylistIdOn`). Each channel's `youTubeChannelSearchForbidden` / `youTubePlaylistQueryIsExpensive` is written back onto its entry; the patch of the organisation's `/additionalYouTubeChannels` (`INewsOrganisationRepository.PatchAdditionalYouTubeChannelFlags`, run before the parent patch so `lastIndexed` is still written last) is guarded so it only applies while the stored channel and playlist ids are unchanged (a curator edit mid-pass wins, and the next pass measures again). Playlist history, order and large-playlist hints stay main-channel only. Logs use the prefix `IndexerCatalogueAdditionalYouTubeChannel`. A pass that skips YouTube skips the additional channels too. |
| Hourly indexer (`PodcastUpdater`) | Podcasts with `Podcast.AdditionalYouTubeChannels` (#1615): after main discovery, each additional channel is discovered as a YouTube-only transient podcast (channel-wide or through that entry's playlist). Videos join the same podcast's discovered list (de-duplicated by YouTube id). Sibling-podcast playlist exclusion runs for each channel-wide main and additional pass. Per-channel indexer flags are written back onto the entry; the podcast save persists them. Logs use the prefix `IndexerPodcastAdditionalYouTubeChannel`. A pass that skips YouTube skips the additional channels too. |
| URL submit (`CatalogueParentLookup`, `PodcastService`) | A video on an additional channel routes to the organisation **or** podcast that holds it (`HoldsYouTubeChannel` / `CatalogueParentYouTubeChannels.Of(…)`). With a playlist on that channel, the playlist-membership tie-breaks use that playlist (never the main one): a playlist-scoped podcast containing the video keeps it, and the organisation's playlist containing it wins over a channel-wide podcast, exactly as the main channel's playlist does. An organisation or podcast that holds any channel (main or additional) is never matched by channel title for that claim. Separately (#1568): a channel-wide holder whose name is not the YouTube channel title defers to the unique live exact-title parent; playlist membership winners are unchanged. |
| Discovery (`EpisodeResultsEnricher`, channel bans, curation submit) | A result on an additional channel matches the organisation **or** podcast that holds it (`HoldsYouTubeChannel`), and reports that channel's playlist via `PlaylistIdOn`. With `indexAllEpisodes` it is index-all when the channel is channel-wide or the video is in that channel's playlist. Channel bans and removed-show suppression on save use the same ownership filters. |
| Admin API uniqueness and claim guard | See Rules. TV shows remain main-channel only. |

## Associated Press (#1366): curator steps

The issue's target is one **Associated Press** organisation (`88acfa0c…`) holding both channels: main
`UC52X5wxOL_s5yw0dQk7NtgA` and AP Archive `UCHTK-2W11Vh1V4uwofOfR4w` (today on `ff5bb494…`).

1. On `ff5bb494…`, clear the AP Archive channel: PATCH `{"youTubeChannelId": ""}`. Otherwise step 2 is
   refused naming `ff5bb494…`. That organisation then stops ingesting new videos.
2. On `88acfa0c…`, PATCH `{"additionalYouTubeChannels": [{"youTubeChannelId": "UCHTK-2W11Vh1V4uwofOfR4w"}]}`
   (add `"youTubePlaylistId"` to index only one AP Archive playlist), or add it in the website's news organisation
   edit dialog.
3. From the next indexer pass, new AP Archive videos are stored under `88acfa0c…`.

**Moving the existing `ff5bb494…` reports:** use the merge tool from #1397, described in
[move-news-reports-between-organisations.md](move-news-reports-between-organisations.md).
`POST newsorganisation/ff5bb494…/reports/move` with `"moveYouTubeChannels": true` moves the reports and
does steps 1 and 2 in one call. Then the admin `DELETE newsorganisation/ff5bb494…?redirectToNewsOrganisationId=88acfa0c…` retires the emptied
organisation.
