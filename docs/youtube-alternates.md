# Additional YouTube uploads (RPP #1411)

A catalogue item (podcast episode, news report, TV episode or film) has one **primary** YouTube link:
`services.youtube` (and the compact `youTubeId`, or a podcast episode's `ids.youtube`). The same report,
episode or film is often uploaded more than once — non-exclusive rights, a broadcaster channel and a
programme channel, a later archive upload. Those extra uploads live on an ordered `additionalYouTube`
list on the same item.

Spotify and Apple stay single-valued.

## Model

Each entry is `{ youTubeId, url, image?, title?, channelId?, channelName?, release?, duration?, sourceEpisodeId?, addedAt }`.
The first entry is the player fallback when the primary is unavailable. Empty lists are omitted (null), like film trailers.

One YouTube video id may belong to only one catalogue item, whether as its primary, an alternate, or a film trailer.
Writes refuse a conflict with 409 naming the holder.

## Move to an existing film

`POST episode/{podcastId}/{episodeId}/film` with `filmId` uses `ServiceLinkMerge`. A service the film has no link
for is added as usual. A **different YouTube** upload is added to `additionalYouTube` instead of a 409, so the
Manic case (two channels with the same film) merges. A different Spotify or Apple link is still a 409. See
[move-episode-to-existing-film.md](move-episode-to-existing-film.md).

## Attach route

`POST episode/{podcastId}/{episodeId}/youtube-alternate` with body `{ targetKind, targetId }` attaches the
episode's YouTube upload (and any other non-conflicting service links) to an existing NewsReport, TvShowEpisode,
Film or Episode as an alternate, then deletes the episode row and points its short link at the owning item.
Same conflict / resume behaviour as Move to an existing film (202 / 400 / 404 / 409 / 500). A re-send after the
episode row is gone is a 404.

## Social-post state goes with the item (#1898)

Moving or attaching an episode must not delete its state: `posted`, `tweeted`, `tweetPost`, `bluesky` and `blueskyPost`
go with it. The skip marker `tweetSkipReason` ("this item cannot form an X post", e.g. `title-too-long`) is **not** carried (#1911): it
describes the source's own title budget and is not a post, so a source with only a skip reason carries nothing and a source with a real tweet
carries the tweet and not the reason; a trailer's `postState` never records it either. Every route that hard-deletes the source episode row carries them in the **same write** as the attach, through
`PostStateCarry.Carry(source, target)` (`RedditPodcastPoster.Models.Catalogue`), so the target is never saved unflagged and the hourly
Tweet and Bluesky jobs (`Tweeted: false` / `!BlueskyPosted` filters) cannot post the same video again.

- A flag is only raised, never lowered. A target's own `tweetPost` / `blueskyPost` is never overwritten; the target takes the source's id only when it has none. `posted` (Reddit) is OR-ed. An unposted source carries nothing.
- Routes that merge into a postable target (film, TV episode, news report, podcast episode): YouTube alternate (all four target kinds,
  the film one through `MergeIntoFilmAsync`), episode to an existing film, episode merge within a podcast. A carry that is the only change
  still counts as work, so a re-attach that adds no links saves the state before the row is deleted.
- Routes that attach to an entry with no posted fields (a film or TV show **trailer**): the trailer stores the state as `postState`
  (`SocialPostState`, same names, omitted when the episode had none). The film or show is **not** flagged (it is a different item
  from the trailer video), and a trailer is never a post candidate, so `postState` is never read by the posters.
- Routes that create or move to a new entry (film, TV episode, news report, podcast move) already copy every field through
  `CatalogueParentKindMapper` / the same object; unchanged.
- Not covered (not API routes): the `FindDuplicateEpisodes` and `AddAudioPodcast` console tools.
- Undo (`undo-attach`, #1876): the restored row brings its own state back from the dump row. For a **YouTube alternate** attach the flag
  stays with the item the tweet's short link resolves to (#1911): after the short link is restored, the undo reads it (`shortner.Read`);
  when it resolves to the restored episode (`{podcast}/{episodeId}`) the target gives back its tweet id / Bluesky post **only where each
  equals the dump row's id** (an equal id proves it was carried; `PostStateCarry.Release`), in the same ETag-guarded write that removes the
  proof. The link must equal exactly what the restore writes (`ShortnerEpisodePath.For`); this verifies our own restore write, not an
  independent source. A legacy flag (`tweeted` / `bluesky`) is **never** lowered, whether the carry copied it or the target held it (they
  cannot be told apart), so release is fully effective only for a source with an id and no legacy flag, or an unflagged target: for a
  source with both, the id is lowered but the target stays tweeted / Bluesky-posted. A target's own different id, or a link that cannot be
  read or still resolves to the target, also leave the target flagged (that can only suppress a post, never repeat one); a curator can clear it with the status PATCH.
  The restore logs `UndoAttachPostState`. A trailer takes its `postState` away with the trailer.
- `SocialPostState.BackfillFor` is all-or-nothing by design (#1911): a trailer that already holds any `postState` is never topped up.

## PATCH

`PATCH` on a film, news report, TV episode or podcast episode accepts:

- `additionalYouTube`: the entries to keep, in display order. Existing entries are identified by `youTubeId`; a
  new entry is added from a YouTube `url`. Omitted entries are removed; `[]` removes all.
- `expectedAdditionalYouTubeIds`: the ids the client last saw. A stored id not in this list is a 409
  (`unexpectedAdditionalYouTubeIds`) and nothing is saved.
- `promoteYouTubeId`: swap that alternate into `services.youtube`. The previous primary becomes an additional
  upload (it is placed first). On a podcast episode the swap also writes `ids.youtube`, the same way a services
  YouTube edit does. On a film, news report or TV episode it syncs the compact `youTubeId`.

A new id that already belongs to another catalogue item is a 409 naming the holder. An id that is the item's
primary (including the primary a `services` change in the same PATCH would produce) is a 400. A film also rejects
an id that is one of its trailers. Curator GETs return `additionalYouTube` for each of these kinds.

Edit Film, Edit news report, Edit TV episode and Edit podcast episode can add or remove additional YouTube links
through this PATCH (RPP #1526).

## Indexer, discovery and paste-a-link

A YouTube id that matches an alternate counts as already in the catalogue (`PlayableServiceUrlFilters` and
`UrlMembershipLookup`, the same path as the Indexer's catalogue-owned guard, #1068). Discovery, the indexer
and Submit / paste-a-link resolve it to the owning item and do not recreate it as a new podcast episode.

## Search

No extra search documents. The item's document carries a retrievable, non-searchable `youTubeAlternates` field:
`{youTubeId}|{release}|{channelName}` (`YouTubeAlternateSearchToken`). The same field is written to Azure Search
and to D1. The Azure pull SQL (`PlayableSearchSql.SiblingQuery` for films, TV and news, and the episode
datasource query in CreateSearchIndex) also projects `youTubeAlternates` from `additionalYouTube`, so a later
pull or indexer run keeps the field. Push paths already send it.

### Merge order

1. Merge the Api PR first (Worker schema migration `0003_youtube_alternates.sql` and `SEARCH_SCHEMA_VERSION` 3).
   Before merging, confirm `GET /search/admin/rebuild` shows no in-flight shadow and no parked generation, so a
   mid-rebuild or a parked swap-back cannot restore a `search_docs` that lacks `youtube_alternates`.
2. Then, **before this RPP PR**, Jon runs:

   `CreateSearchIndex --update-existing --index cultpodcasts --datasource cultpodcasts-ds --all-playables`

   `--all-playables` is required so the TV and news sibling datasources get the new projection too (films are
   push-only and do not use the pull SQL). Do not pass `--teardown-index`. `--reset-high-water-mark` is only
   needed if existing pull-indexed documents already have `additionalYouTube` the previous query omitted; none
   should, until this RPP is merged. Do not run this command as part of opening or reviewing the PR.
3. Merge this RPP PR (it starts sending `youTubeAlternates` on search documents).
4. Merge the website PR.

The D1 Worker accepts the field once its schema migration is applied (step 1).

## Website

The item page shows the primary player, with "Also on YouTube" links (channel name and date) for alternates.
If the primary is unavailable, the player falls back to the first alternate. Old short links of attached
re-uploads redirect to the owning item.

## Export

Catalogue documents already carry `additionalYouTube` as stored. PublicDatabase exports include the field on
films, TV episodes, news reports and podcast episodes.

## Production attachments

The twelve #1409 re-upload rows waiting on this are **not** attached automatically. Each is one attach call,
and production writes need Jon's OK.

## Undo

An attach can be undone per episode with `POST episode/{podcastId}/{episodeId}/undo-attach` (admin; #1876). See [episode-attach-restore.md](episode-attach-restore.md).
