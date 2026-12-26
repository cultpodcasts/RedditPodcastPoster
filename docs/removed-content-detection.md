# Removed-content detection (#1935)

A **read-only** report of items the publisher has removed, for one series. It writes nothing: no Cosmos, search, D1, short
link or post. A removal stays a curator decision made later through the existing route (slice B).

## Run it (read-only)

```powershell
dotnet run --project Console-Apps/RemovedContentReport -- --podcast "Jenesis Productions"
# or: --podcast-id <guid> | --podcast jenesis_productions (file key)
# other series: --type tv-show|news-organisation|news-show with --name "<name>" or --id <guid>
# options: --max-quota-units 50 (default) · --max-thumbnail-probes 200 · --skip-thumbnails · --include-all
```

Needs the shared console user-secrets / `RedditPodcastPoster_` env vars: `cosmosdb:*` (read) and one
`youtube:Applications` entry with `Usage` `Cli`. Logs go to stderr, the report to stdout. Exit 0 = report printed,
2 = series not found, ambiguous or an unusable selector.

## Series types

`--type` is `podcast` (default), `tv-show`, `news-organisation` or `news-show`; the enum names (`TvShow`,
`NewsOrganisation`, `NewsShow`) are accepted, in any case. `--name` is the exact name or file key within the type and
must match one series; `--id` is its GUID, never a short id. Film is not a series. A news organisation covers all of its
reports, its news shows' included; a news show covers only its own reports. Items already removed are left out.

Catalogue items hold links rather than Spotify or Apple ids. A held Spotify or Apple link, or a link on any other
service (for example Netflix or BBC), on a catalogue item or a podcast episode, counts as held and unchecked (with `--check-spotify` / `--check-apple`, a Spotify or Apple link that names an episode id is asked about, up to the caps), so it
can make an item PartiallyUnavailable but never LikelyRemoved.

## Spot check (#2040, read-only)

```powershell
dotnet run --project Console-Apps/RemovedContentReport -- --spot-check
# options: --sample-size 40 · --recent-days 90 · --max-series 60 · --seed <n>, plus the budgets above
```

Takes one recent and one older item from each of a random run of podcasts, TV shows and news organisations that are not
removed, until the sample is full or `--max-series` series have been read. Half the sample is recent. It takes no series
selector. Each item is judged alone, so no publisher-purge pattern is applied; sweep a candidate's series (the command is
printed) before acting. The seed is printed; the same seed over unchanged data takes the same sample.

Candidates and the run total are logged at Warning: `RemovedContentSpotCheck.Candidate` and
`RemovedContentSpotCheck.Summary`. Keep those prefixes stable.

Limits: the draw is by series, then by item, so an item in a small series is more likely to be picked than one in a large
series. Films are not sampled. Cost is one id-and-name read of every series plus a full read of each series sampled; it
has not been measured in request units. Nothing runs it on a schedule yet.

## What it checks

| Signal | Source | Strength |
|---|---|---|
| YouTube video not returned / private / deleted / rejected | batched `videos.list?part=status`, 50 ids a call, 1 quota unit a call, counted and printed, capped by `--max-quota-units` | strong |
| Spotify / Apple episode not found (opt-in) | one exists-by-id request per held id, `--check-spotify` / `--check-apple`, only for items with no playable YouTube upload, newest first, capped by `--max-spotify-checks` / `--max-apple-checks` (50 each) | strong: not-found only, never an error or rate limit |
| Stored YouTube thumbnail serves no real image | `IYouTubeThumbnailResolver.IsStoredImageUsableAsync` (no quota); a timeout is a failed check, never "unusable" | weak: corroborates, never decides |
| Series pattern | more than half of the conclusive episodes LikelyRemoved (gone from every held service; PartiallyUnavailable never counts), at least 5 conclusive, and not more Unknown than conclusive. The report also prints the YouTube-side share (LikelyRemoved + PartiallyUnavailable) separately, labelled as such | corroborates every candidate (confidence to High) |

A stored YouTube id and the linked video (services.youtube.url) can differ. Both are asked, and one available upload keeps the item available.

Rules (pure, `Console-Apps/RemovedContentReport/Detection/RemovedContentAssessor.cs`, tests `RemovedContentAssessorRules`):
an episode is **Available** if any held service (a YouTube upload including an `additionalYouTube` alternate, Spotify, Apple) has it;
**LikelyRemoved** only when every held service says gone; **PartiallyUnavailable** when one is gone and the rest were not checked
(for example YouTube gone, Spotify id held); **Unknown** on any error, quota stop, budget stop or missing id. Confidence: Medium for a
not-returned or private video; High for a deleted/rejected upload, two services gone, a failing thumbnail alongside, or a purge series.
`videos.list` with an API key gives no reason for an absent video, so "deleted", "private" and "channel terminated" are reported as
*not returned* unless YouTube returns the item with a `deleted` / `rejected` / `private` status.

### Spotify and Apple checks (#2042)

They use the lookup clearing-house's exists-by-id use case (`Class-Libraries/RedditPodcastPoster.EpisodeLookup/README.md`):
one fetch, no fall-through. Off unless asked for, so the report still runs with only Cosmos and YouTube settings.

```powershell
dotnet run --project Console-Apps/RemovedContentReport -- --podcast "<name>" --check-spotify --check-apple
```

`--check-spotify` needs the `spotify:*` settings; Apple needs none (the token is read from Apple's page).
A platform's checks stop at its cap, at the first rate limit, or after three failures in a row; unasked items stay
`NotChecked`. The requests also work with `--spot-check`. Request caps count ids asked, not the client's own retries.

An Apple episode the US storefront does not have is asked for in the GB storefront too; only a 404 from both is read as gone.

Not verified against the real services: that Apple's amp-api answers 404 (rather than an empty list, which is read as an
error) for a removed episode, and that a Spotify episode merely unavailable in market GB is not answered as not found.
Check both on a first run before relying on a `LikelyRemoved` that rests on them.

## Catalogue availability audit (#2145, slice of #1887)

A second mode of the same tool. It reads an export of the search catalogue and checks every distinct video id once with
YouTube's public oEmbed. It opens no database and writes only its own answers file.

```powershell
dotnet run --project Console-Apps/RemovedContentReport -- --availability-audit films.json episodes-1.json --results availability.jsonl
# options: --max-checks 3000 (per run) · --delay-ms 1200 (floor) · --second-check [--max-quota-units 50]
```

- The export is the JSON answer of a read-only query of `search_docs`:
  `SELECT id, kind, title, youtube_id, youtube_alternates, release FROM search_docs` (a production read, run by the
  operator, not by the tool).
- 200 is available, 404 is dead, 401 or 403 is **needs a look**: a video that only cannot be shown on other sites is
  not dead. `--second-check` asks `videos.list` about those only; a video returned as public or unlisted is available,
  one not returned, private, deleted or rejected is dead. It needs the CLI YouTube key.
- Any other status, or no answer, is **other**: listed and counted, not kept in the answers file.
- A dead primary is only marked `replace or remove` when every alternate is dead; otherwise check the alternate first.
- A 429 or 5xx stops the run (exit 3). Run it again with the same `--results` file to resume. An answer in that file is
  not asked for again, so delete the file to check afresh.
- Items already marked removed are not in the search catalogue, so this does not find ones made public again (#1887).

## Trace: what exists today (file:line at `98a38b21`)

**Flags**
- `Playable.Removed` `Models/Catalogue/Playable.cs:150`, `Ignored` `:146`, denormalised `ParentRemoved` `:210`, `IsRemoved()` `:229`.
- `Publisher.Removed` `Models/Catalogue/Publisher.cs:41` (podcast, TV show, news org), `IndexRemoved` `:51`, `IsRemoved()` `:94`.
- `podcast.Removed` is the removal flag: `Episode.cs:186` re-syncs `ParentRemoved` from the live podcast; posters read `podcast.Removed`
  (`SocialPosting/Episodes/PodcastEpisodeFilter.cs:41`) and filter episodes `Removed: false, Ignored: false` (`:54`).
- Episode-level `Removed` is also read by the YouTube URL resolver (`PodcastServices.YouTube/Resolvers/YouTubeUrlResolver.cs:221`).

**Availability checks that exist**
- YouTube members-only: `VideoExtensions.IsMembersOnly` (`PodcastServices.YouTube/Extensions/VideoExtensions.cs:31`), used by `YouTubeEpisodeProvider.cs:328`. Nothing checks deleted/private.
- Spotify non-playable (`restrictions.reason`, #1795; EpisodeLookup README); 404 on a direct fetch throws `EpisodeNotFoundException` (`SpotifyClientWrapper.cs:294`). Apple: none.
- Existing `videos.list` wrapper `YouTubeVideoService.GetVideoContentDetails` (`PodcastServices.YouTube/Video/YouTubeVideoService.cs`) batches **5** ids, needs an `IndexingContext`, and records quota through the tracker (which persists to Cosmos); the report therefore has its own 50-id reader and does not use the tracker.

**Thumbnails**
- `YouTubeThumbnailResolver` (`Thumbnails/YouTubeThumbnailResolver.cs`, `IsStoredImageUsableAsync` `:77`) chooses and probes images; never clears one.
- Indexer `YouTubeThumbnailRecheck`: `PodcastServices/Thumbnails/RecentYouTubeThumbnailRechecker.cs` (window `:49`, re-resolve cap `:112`, probe `:92`); only recent `maxresdefault`/`hq720` images, and it re-resolves rather than removes (docs/youtube-thumbnails.md).

**Cleanup tooling**
- `RemoveEpisodes` console (`Console-Apps/RemoveEpisodes/Processor.cs`): search-query driven, sets `episode.Removed = true` (dry-run unless `-r`) and deletes the Azure Search documents; does not touch D1 or short links.
- `FindDuplicateEpisodes` console: duplicates only, dry-run by default (`-n` to apply). Not a removal detector.
- No existing tool detects publisher-removed content.

**Existing removal route and what a removal does**
- `PATCH episode/{podcastId}/{episodeId}` (`Cloud/Api/Controllers/EpisodeController.cs:149`) with `removed=true`: `EpisodeChangeApplier.cs:96` sets the flag; `EpisodeUpdateService.cs:267-270` then calls `searchIndexCleanup.DeleteSearchEntry` (Azure Search, then D1 via `CatalogueD1Mirror.DeleteRemovedAsync`, `Api/Services/Episodes/EpisodeSearchIndexCleanup.cs:14,46`) and `shortnerService.Delete` (`UrlShortening/Services/IShortnerService.cs:11`).
- Search/D1 eligibility already excludes removed episodes and removed parents: `EntitySearchIndexer/EpisodeSearchIndexEligibility.cs:16`, `D1Search/D1SearchEligibility.cs:22`, `D1SearchCatalogue.cs:131-134`.
- Social post state: removal keeps the episode row, so `posted` / `tweeted` / `bluesky` flags stay on it. `PostStateCarry.Carry` (`Models/Catalogue/PostStateCarry.cs:20`) only matters for routes that hard-delete a row; a removal flag is not one.
- Short link: a removal deletes the short link (above); there is no 301 to a replacement. Whether a removed item's short URL should redirect is a slice B decision.

## Slice B (not built; comment on #1935, no ticket)

The series selector above has shipped. Still to build: curator apply / UI: list candidates from this report, confirm per episode, set `removed` through the PATCH route above,
keep short-link behaviour and D1 delete as the route does them, backup first (fresh full CosmosDbDownloader dump) and
Jon's typed approval. Also: running the spot check on a schedule.

## Zero-writes guarantee: how it is held

`AddRepositories()` registers write-capable Cosmos repositories, so the guarantee is not that writing is impossible: it is that the
processor has no write path, backed by structure rules (`RemovedContentReportStructureRules`): the console's real
`AddRemovedContentReportConsoleServices()` registrations contain no search, D1, shortener, posting,
content-publisher or Cloudflare namespace (the one allowed exception to reading only Cosmos and YouTube is the
read-only episode existence check behind `--check-spotify` / `--check-apple`, with its Spotify and Apple clients), and the processor's constructor dependencies are pinned by reflection, so adding a
writer fails a test. A read-only repository wrapper would make it structural; it is a follow-up, not in this slice.

## Thumbnail probe bounds

Stored images are probed newest first, at most `--max-thumbnail-probes` (default 200), 4 at a time; the rest are NotChecked.
`IsStoredImageUsableAsync` treats any non-2xx answer, 429 and 5xx included, as unusable (a failed check at worst: the signal is weak
and never decides); a timeout is a failed check.
