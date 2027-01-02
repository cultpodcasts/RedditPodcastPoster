# Console apps

Local CLI tools for indexing, enrichment, discovery ops, search maintenance, and config helpers. They share one user-secrets store (`UserSecretsId` on each `.csproj`) and accept `RedditPodcastPoster_`-prefixed environment variables. See the root [README](../README.md#configuration) for secrets setup.

## How to run

```powershell
# From repo root
dotnet run --project Console-Apps/<AppName> -- [args]

# After publishing to PATH (see below)
<AppName> [args]
```

Published executable name matches the project name (e.g. `Index`, `PublishR2`, `MigrateConfig`). Most apps use [CommandLineParser](https://github.com/commandlineparser/commandline) (`Parser.Default.ParseArguments<…>`).

```powershell
.\scripts\publish-console-apps.ps1
# Opt out of concurrent publish (default is parallel after a sequential pre-build; requires pwsh 7+):
.\scripts\publish-console-apps.ps1 -Sequential
```

Defaults to `artifacts\tools\` (gitignored). Publish is **parallel by default** (sequential pre-build, then concurrent `dotnet publish`; `-ThrottleLimit` defaults to `4`). Pass `-Sequential` for one-at-a-time publish. `ThrowawayConsole` is excluded from publish. Apps publish self-contained (single-file) by default.

For `--help` on CommandLineParser apps, pass `-- --help` after `dotnet run` (or run the published exe with `--help`).

---

## Core pipeline

### Hero promotion sign-in (Index, SubmitUrl)

`Index` and `SubmitUrl` promote hero episodes through the api Worker with **your own** Entra token from the Azure CLI ([#2023](https://github.com/cultpodcasts/RedditPodcastPoster/issues/2023)). No secret is stored, and they do not use Auth0 for this.

1. `az login --tenant <tenant id>`
2. In the shared user secrets: `entra:Scope` (`api://<appId>/.default`, the api Worker's app registration) and `entra:TenantId`. Remove `auth0client:ClientId` and `auth0client:ClientSecret`; keep `auth0client:Domain` and `auth0client:Audience`, which the search writer still uses.

The api Worker accepts your token on `POST /hero-curation/episodes` once the one-off set-up is done: the Worker secret `entraConsoleClientId`, and in Entra the delegated scope `access_as_user` and the `HeroCuration.Write` app role on your account ([steps](https://github.com/cultpodcasts/Api/blob/main/docs/entra-machine-writers.md#console-sign-in-index-submiturl)). Without it, or without `az login`, the run still processes its episodes, logs `Hero auto-promote: failed posting` and does not promote them. A failed sign-in is not retried in the same run. Search writes keep their own Auth0 client (`d1Search:ClientId` / `ClientSecret`).

### Index

**Purpose:** Index episodes for one or more podcasts (local equivalent of indexer work).

**Run:** `dotnet run --project Console-Apps/Index --` · PATH: `Index`

| Option | Description |
|--------|-------------|
| `-p, --podcast-id` | Podcast GUID |
| `-n, --podcast-name` | Podcast name |
| `-u, --use-single-podcast-name-flow` | Single matching podcast name flow |
| `-r, --released-since` | Index episodes released within this many days (default `2`) |
| `-y, --skip-expensive-youtube-queries` | Skip expensive YouTube queries |
| `-d, --skip-podcast-discovery` | Skip podcast discovery (default `true`) |
| `-s, --skip-expensive-spotify-queries` | Skip expensive Spotify queries |
| `-t, --skip-youtube-url-resolving` | Skip YouTube URL resolution |
| `-f, --skip-spotify-url-resolving` | Skip Spotify URL resolution |
| `-i, --skip-spotify-indexing` | Skip Spotify indexing |
| `-x, --no-index` | Do not reindex search index |
| `-o, --force-index` | Force index-all-episodes |
| `--reindex-search` | Skip platform update; re-push all episodes for `--podcast-id` / `--podcast-name` to Azure Search from Cosmos |

### Discover

**Purpose:** Run podcast discovery locally (Listen Notes, Spotify, YouTube, Taddy), or pull unprocessed remote discovery results.

**Run:** `dotnet run --project Console-Apps/Discover --` · PATH: `Discover`

| Option | Description |
|--------|-------------|
| `-r, --number-of-hours` | Search window as timespan (`6:10:00`) or whole hours (`7`) — mutually exclusive with `-t` |
| `-t, --time-since` | Discover items released since this time — mutually exclusive with `-r` |
| `-l, --include-listen-notes` | Search Listen Notes (default `true`) |
| `-d, --include-taddy` | Search Taddy (default `true`) |
| `-s, --exclude-spotify` | Exclude Spotify (default `false`) |
| `-y, --include-youtube` | Search YouTube (default `true`) |
| `-e, --enrich-listennotes-from-spotify` | Enrich Listen Notes from Spotify (default `true`) |
| `-a, --enrich-spotify-from-apple` | Enrich Spotify from Apple (default `true`) |
| `-o, --taddy-offset` | Extra Taddy lookback for indexing delay (default `02:00:00`) |
| `-u, --use-remote` | Load/display unprocessed Cosmos discovery from cloud Discover, mark processed; skips live search |

### Poster

**Purpose:** Post recent episodes to Reddit / Twitter / Bluesky (and related publish steps).

**Run:** `dotnet run --project Console-Apps/Poster --` · PATH: `Poster`

| Option / value | Description |
|----------------|-------------|
| `[released-within-days]` | Positional; days window (default `2`) |
| `-p, --podcastid` | Podcast GUID |
| `-e, --episodeid` | Episode GUID |
| `-n, --name` | Podcast name (partial match) |
| `-y, --youtube-primary-post-service` | Prefer YouTube link when available |
| `-g, --ignore-apple-grace-period` | Ignore Apple URL grace period |
| `-t, --skip-tweet` | Skip Tweet |
| `-b, --skip-bluesky` | Skip Bluesky |
| `-w, --skip-publish` | Skip publish |
| `-r, --skip-reddit` | Skip Reddit |
| `-f, --flip-when-ignored` | Flip ignored to false and post |

### SubmitUrl

**Purpose:** Submit a URL (or file of URLs) via the same path as the API.

**Run:** `dotnet run --project Console-Apps/SubmitUrl --` · PATH: `SubmitUrl`

| Option / value | Description |
|----------------|-------------|
| `<url or file>` | Optional positional when using `--episode-id`; otherwise required URL or file of URLs |
| `-e, --episode-id` | Existing episode GUID(s) to refresh from stored `services.{streamingKey}.url` (repeatable; **requires** `-r`) |
| `-f, --submit-urls-in-file` | Treat positional as a file of URLs |
| `-p, --podcastid` | Podcast to add episode to |
| `-y, --skip-youtube-url-enrichment` | Skip YouTube URL resolving |
| `-a, --acknowledge-expensive-queries` | Allow expensive queries |
| `-m, --match-other-services` | Match other services |
| `-d, --dry-run` | Run matching, but do not write the database or the search index |
| `-i, --no-index` | Do not reindex search index |
| `-l, --is-internet-archive-playlist` | URL is an Internet Archive playlist |
| `-c, --create-podcast` | Create new podcast |
| `-r, --refresh-meta` | Overwrite title/description/release/length/image on an existing matched episode |

Refresh timing/meta for episodes that already have a streaming URL in Cosmos (e.g. submitted before extract recovered duration/release):

```powershell
SubmitUrl -r -e 07738dfc-2692-4449-b4ba-51f90acdf095
SubmitUrl -r `
  -e 8f3dd364-c400-4994-ac9f-14c081afa388 `
  -e a2a81a86-5ae7-47fc-8263-c649c99900a7
```

`--episode-id` cannot be combined with a positional url/file, `-f`, `-l`, or `-c`. Spotify/Apple/YouTube-only episodes are rejected (no streaming scrape URL).

---

## Folded apps (triage consolidations)

### PublishR2

**Purpose:** Publish static content to Cloudflare R2 and subject flairs to Reddit. Replaces former `R2Publisher` / `FlairPublisher`. Modes are CommandLineParser verbs; R2 verbs dispatch to `R2PublishRequest`/`R2PublishProcessor`, `flairs` to `FlairPublishRequest`/`FlairPublishProcessor`.

**Run:** `dotnet run --project Console-Apps/PublishR2 --` · PATH: `PublishR2`

**Verbs** (default `languages`):

| Verb | Effect |
|------|--------|
| `languages` | `R2PublishProcessor` — languages list to R2 |
| `people` | `R2PublishProcessor` — People register to R2 |
| `search-suggestions` | `R2PublishProcessor` — typeahead match index to R2 (subjects, podcasts, TV shows, news organisations, films; films carry `id`) |
| `subjects` | `R2PublishProcessor` — subjects name list to R2 |
| `homepage` | `R2PublishProcessor` — homepage JSON to R2 |
| `lookups` | languages + people + search-suggestions + subjects, then flairs (**not** homepage / feed) |
| `flairs` | `FlairPublishProcessor` — subject flairs to R2 (from Cosmos) |
| `all` | R2 languages+people+search-suggestions+homepage, then flairs |

```text
PublishR2
PublishR2 people
PublishR2 homepage
PublishR2 search-suggestions
PublishR2 subjects
PublishR2 lookups
PublishR2 flairs
PublishR2 all
```

After a run that published `search-suggestions` and/or `homepage`, `PublishR2` prints an `ACTION:` block with the exact `cf cache purge …` command (PowerShell) that clears those Api Worker edge-cached URLs, plus a verify line. Run it, or the Api keeps serving the old copy until `max-age` expires. No token or setting is needed by `PublishR2` itself. See [docs/api-cache-purge.md](../docs/api-cache-purge.md).

### MigrateConfig

**Purpose:** Convert local config JSON to Azure function app-setting JSON. Replaces `SecretsToFunctionSettings` and `LaunchSettingsToAppSettings`. CommandLineParser verbs dispatch to `SecretsRequest`/`SecretsProcessor` or `LaunchSettingsRequest`/`LaunchSettingsProcessor`.

**Run:** `dotnet run --project Console-Apps/MigrateConfig --` · PATH: `MigrateConfig`

| Verb | Usage |
|------|-------|
| `secrets` | `MigrateConfig secrets <secrets-json-path>` |
| `launch-settings` | `MigrateConfig launch-settings <launch-settings-path> <profile-name>` |

```text
MigrateConfig secrets path-to-secrets.json
MigrateConfig launch-settings Cloud/Indexer/Properties/launchSettings.json Indexer
```

### RemoveEpisodes

**Purpose:** Mark matching search episodes as removed (the search is limited to `Episode` documents; the index also holds TV show episodes, films and news reports, which are left alone), restore from a prior remove log, or undo an accidental podcast removal (`restore-podcast`). `restore` folds former `UnremoveEpisodes` via `RestoreRequest`/`RestoreProcessor`; remove uses `RemoveRequest`/`Processor`.

**Run:** `dotnet run --project Console-Apps/RemoveEpisodes --` · PATH: `RemoveEpisodes`

**Verbs:**

#### `remove` (default)

| Option / value | Description |
|----------------|-------------|
| `<query>` | Required search query |
| `[throttle]` | Max episodes to remove (default `5`) |
| `-n, --not-whole-term` | Do not treat query as a quoted term |
| `-r, --non-dry-run` | Persist changes (default is dry-run) |

#### `restore`

| Option / value | Description |
|----------------|-------------|
| `<filename>` | Log file listing episodes to restore |

```text
RemoveEpisodes "some query" 10
RemoveEpisodes remove "some query" --non-dry-run
RemoveEpisodes restore removed-episodes-log.txt
```

#### `restore-podcast` (undo an accidental podcast removal)

Removing a podcast in the UI/API (`PodcastUpdateService`, `removed: true`) is a **soft delete**: it sets
`podcast.removed = true`, stamps `parentRemoved = true` on every episode, deletes every episode's Azure Search
document and deletes every episode's short-URL (Cloudflare KV) key. It does **not** change `episode.removed`.

`restore-podcast` reverses that: `podcast.removed = false`, clears `parentRemoved` on its episodes, re-indexes the
episodes that are not themselves `removed` (the indexer applies `EpisodeSearchIndexEligibility`), and re-writes
their short-URL keys (existing keys are left alone). Episodes removed before or independently of the podcast stay
removed. Dry run by default; idempotent, so re-run after a partial failure.

| Option | Description |
|---|---|
| `-i`, `--podcast-id` | Podcast id(s), comma separated |
| `-p`, `--podcast-name` | Exact podcast name(s), `\|` separated; each must match exactly one podcast (else exit 2) |
| `--skip-shortner` | Do not re-create short-URL keys |
| `-r`, `--non-dry-run` | Persist (Cosmos, search index, short URLs) |

```bash
RemoveEpisodes restore-podcast --podcast-name "Some Podcast"            # dry run: lists podcast + episode ids
RemoveEpisodes restore-podcast --podcast-id <id1>,<id2> --non-dry-run   # apply
```

**Exit codes / recovery:** `0` success · `1` Cosmos restored but a side effect (search re-index or short-URL write) failed for at least one podcast, or Ctrl+C mid-apply. Re-run the same command; it is idempotent: Cosmos saves are skipped once restored, search is re-indexed again and only missing short-URL keys are written (or `KVWriter --episode-guid <id>` for a single short URL) · `2` no/unknown/ambiguous target, nothing written.

`restore-podcast --non-dry-run` needs the same secrets as `KVWriter` (Cosmos, search, Cloudflare `shortner`/KV) via user-secrets or `RedditPodcastPoster_` env vars.

---

## Enrichment and podcast intake

### EnrichExistingEpisodesFromPodcastServices

**Purpose:** Backfill Spotify / Apple / YouTube URLs on existing episodes.

**Run:** `dotnet run --project Console-Apps/EnrichExistingEpisodesFromPodcastServices --` · PATH: `EnrichExistingEpisodesFromPodcastServices`

| Option | Description |
|--------|-------------|
| `-r, --released-since` | Enrich episodes released within this many days |
| `-y, --skip-youtube-url-enrichment` | Skip YouTube URL resolving |
| `-p, --podcast-id` | Podcast GUID |
| `-n, --podcast-name` | Podcast name |
| `-a, --acknowledge-expensive-queries` | Allow expensive queries |

### EnrichYouTubeOnlyPodcasts

**Purpose:** Enrich YouTube-only channel podcasts (playlist ingest).

**Run:** `dotnet run --project Console-Apps/EnrichYouTubeOnlyPodcasts --` · PATH: `EnrichYouTubeOnlyPodcasts`

| Option | Description |
|--------|-------------|
| `-p, --podcast-id` | Podcast GUID |
| `-i, --youtube-playlist-id` | YouTube playlist id |
| `-n, --podcast-name` | Podcast name |
| `-r, --released-since` | Only ingest items released within these days |
| `-a, --acknowledge-expensive-query` | Acknowledge expensive playlist query |
| `-s, --include-shorts` | Include Short videos |

### EnrichPodcastWithImages

**Purpose:** Enrich podcast or subject images.

**Run:** `dotnet run --project Console-Apps/EnrichPodcastWithImages --` · PATH: `EnrichPodcastWithImages`

| Option | Description |
|--------|-------------|
| `-n, --podcast` | Podcast name / partial match (selector group) |
| `-s, --subject` | Subject to enrich with images (selector group) |

### AddAudioPodcast

**Purpose:** Add a podcast from Spotify or Apple id.

**Run:** `dotnet run --project Console-Apps/AddAudioPodcast --` · PATH: `AddAudioPodcast`

| Option / value | Description |
|----------------|-------------|
| `<podcast-id>` | Required Spotify or Apple id |
| `[episode-title-regex]` | Optional title regex for occasional-cult-series |
| `-a, --apple-podcast-authority` | Use Apple for release authority |
| `-m, --spotify-market` | Spotify market to search |

### AddYouTubeChannelAsPodcast

**Purpose:** Add a YouTube channel as a podcast.

**Run:** `dotnet run --project Console-Apps/AddYouTubeChannelAsPodcast --` · PATH: `AddYouTubeChannelAsPodcast`

| Value | Description |
|-------|-------------|
| `<channel-name>` | YouTube channel name |
| `<most-recent-upload-name>` | Title of the channel’s most recent upload |

### CategorisePodcastEpisodes

**Purpose:** Categorise / subject-tag podcast episodes.

**Run:** `dotnet run --project Console-Apps/CategorisePodcastEpisodes --` · PATH: `CategorisePodcastEpisodes`

| Option | Description |
|--------|-------------|
| `-p, --podcast-ids` | Comma-separated podcast GUIDs |
| `-n, --podcast-partial-match` | Podcast name / partial match |
| `-a, --recent` | Categorise recently indexed episodes |
| `-c, --Commit` | Commit changes |
| `-r, --Reset-Subject` | Reset subjects |

### EpisodeLanguageBackfill

**Purpose:** Backfill episode language fields (dry-run unless `--apply`).

**Run:** `dotnet run --project Console-Apps/EpisodeLanguageBackfill --` · PATH: `EpisodeLanguageBackfill`

| Option | Description |
|--------|-------------|
| `-a, --apply` | Apply changes; without this flag, report only |

### HydrateEpisodePodcastProjections

**Purpose:** One-off (#1477) for episodes whose denormalised podcast projection (`podcastName`, `publisherSearchTerms`, `parentRemoved`) lags the live podcast — the same lag that makes D1 incremental reconcile re-send them on every podcast `_ts` bump. Default is dry-run (counts + sample ids). `--apply` runs `Episode.SetPodcastProperties` and saves; do **not** use against production without explicit approval.

**Run:** `dotnet run --project Console-Apps/HydrateEpisodePodcastProjections --` · PATH: `HydrateEpisodePodcastProjections`

| Option | Description |
|--------|-------------|
| `-a, --apply` | Write Cosmos; without this flag, report only |
| `-p, --podcast-id` | Optional podcast GUID to scan only that show |
| `--sample-limit` | Max sample episode ids to log (default `20`; `0` = unlimited) |

```powershell
dotnet run --project Console-Apps/HydrateEpisodePodcastProjections --
dotnet run --project Console-Apps/HydrateEpisodePodcastProjections -- --podcast-id <guid>
# After review + explicit production OK:
dotnet run --project Console-Apps/HydrateEpisodePodcastProjections -- --apply
```

### RemovedContentReport

**Purpose:** Read-only report of items a publisher has removed from one series, a podcast, TV show, news organisation or news show (`--type`, `--name` or `--id`) (#1935): batched YouTube `videos.list` availability (50 ids a call, quota units counted and capped), a weak stored-thumbnail signal, per-episode verdict, confidence and evidence, and a series-level publisher-purge pattern. Never writes Cosmos, search, D1, short links or posts. Held Spotify and Apple episodes are asked after only with `--check-spotify` / `--check-apple` (capped, #2042). `--spot-check` instead samples recent and older items across series (#2040). See [docs/removed-content-detection.md](../docs/removed-content-detection.md).

**Run:** `dotnet run --project Console-Apps/RemovedContentReport --` · PATH: `RemovedContentReport`

| Option | Description |
|--------|-------------|
| `-p, --podcast` | Exact podcast name or file key (must match exactly one) |
| `-i, --podcast-id` | Podcast GUID (alternative to `--podcast`) |
| `--max-quota-units` | YouTube quota budget (default `50`; one `videos.list` call of up to 50 ids is one unit) |
| `--max-thumbnail-probes` | Most stored thumbnails to probe, newest first, 4 at a time (default `200`) |
| `--skip-thumbnails` | Do not probe the stored YouTube thumbnails |
| `--include-all` | Also list Available and Unknown episodes |

### EpisodeLanguageRedetectReport

**Purpose:** Read-only report (#1957 slice A) of each not-removed episode's stored `Language` beside what `CatalogueLanguageDetector` detects from its title and description. Per podcast and per language counts, stored-to-detected pair counts with sample rows, per-episode disagreement lines with the matched-word evidence. Stored null is English (never the podcast default); a null detection is "undetected", never a mismatch; a detection of a language whose word list has no native review (default `nr st tn ts ve nso ss da no`) is labelled unreviewed. YouTube's declared language is not used. No podcast-level recommendation. Never writes anything (a reviewed apply is slice B). Reads: one projected single-partition episode query per podcast, capped by `--max-episodes-per-podcast`.

**Run:** `dotnet run --project Console-Apps/EpisodeLanguageRedetectReport --` · PATH: `EpisodeLanguageRedetectReport`

| Option | Description |
|--------|-------------|
| `-p, --podcast` | Podcast name or file key; repeatable. Default: every podcast |
| `--unreviewed-language` | ISO code with an unreviewed word list; repeatable. Replaces the default set |
| `--max-episodes-per-podcast` | Most episodes read per podcast (default `5000`) |
| `--sample-rows` | Sample rows per language pair (default `5`) |
| `--include-all` | List every episode, not only disagreements |

### EpisodeLanguageRedetectApply

**Purpose:** Slice B of #1957 (#1966): sets `Episode.Language` on reviewed episodes only, through the curator `PATCH episode/{podcastId}/{episodeId}` route with only `lang`. Dry-run by default. Changes no podcast, no show default and no other field. Jon runs it; agents never run it against production. Steps and safeguards: [episode-language-redetect-apply.md](../docs/episode-language-redetect-apply.md).

**Run:** `dotnet run --project Console-Apps/EpisodeLanguageRedetectApply --`

| Option | Description |
|--------|-------------|
| `--plan` | Required. Plan file: written when `--podcast` and `--language` are given, otherwise read |
| `-p, --podcast` | Podcast name or file key; repeatable. No "all podcasts" |
| `-l, --language` | Target language code; repeatable. Unreviewed lists are refused |
| `--apply` | Write. Without it nothing is written to the catalogue |
| `--approval` | The phrase the dry run printed for this exact plan |
| `--backup-dir` | CosmosDbDownloader folder: under 12 hours old to apply; the apply's own dump to revert |
| `--max-per-podcast` | Cap per podcast (default `25`) |
| `--api` | Curator API (default `https://api.cultpodcasts.com`) |

### UnusableFileKeyAudit

**Purpose:** Read-only count of podcast / TV show / news organisation / film rows whose `fileKey` fails `FileKeyFactory.IsUsableFileKey` (empty, placeholder slug, wrong prefix). Use the totals to decide whether a consent-gated `RepairIfUnusable` backfill is needed (#1167). Never writes Cosmos.

**Run:** `dotnet run --project Console-Apps/UnusableFileKeyAudit --` · PATH: `UnusableFileKeyAudit`

| Option | Description |
|--------|-------------|
| `-k, --kind` | `all` (default), `podcast`, `tvshow`, `news`, or `film` |
| `-l, --list` | Log sample unusable rows (id, name, fileKey) |
| `--sample-limit` | Max samples per kind when listing (default 50; `0` = unlimited) |

### StoredHashtagAudit

**Purpose:** Read-only count of subject / podcast / TV show / news organisation / film / episode / TV-episode / news-report rows whose stored `HashTag` fails `HashtagText.IsReproducedAsIs` (hyphen, ampersand, apostrophe, etc.). Use the totals to decide whether a consent-gated cleanup is needed after the Bluesky facet boundary fix (#1082). Posting already omits non-reproducible tags. Never writes Cosmos.

**Run:** `dotnet run --project Console-Apps/StoredHashtagAudit --` · PATH: `StoredHashtagAudit`

| Option | Description |
|--------|-------------|
| `-k, --kind` | `all` (default), `subject`, `podcast`, `tvshow`, `news`, `film`, `episode`, `tvshowepisode`, or `newsreport` |
| `-l, --list` | Log sample non-reproducible rows (id, name/title, stored, ToTagText) |
| `--sample-limit` | Max samples per kind when listing (default 50; `0` = unlimited) |

### SeedTitleCasingRules

**Purpose:** Seed a per-language `TitleCasingRules` document (default `en`) from static lower-case words + legacy LookUps KnownTerms. Dry-run unless `--apply`. Do not run `--apply` against production without explicit approval.

**Run:** `dotnet run --project Console-Apps/SeedTitleCasingRules --` · PATH: `SeedTitleCasingRules`

| Option | Description |
|--------|-------------|
| `-a, --apply` | Write the document; without this flag, report only |
| `-l, --language` | Language code (default `en`) |

### MigrateLanguageIgnoredSubjects

**Purpose:** Two-phase migration of non-English podcast `ignoredSubjects` into per-language `TitleCasingRules.ignoredSubjects`. Dry-run by default. Phase 1 writes TitleCasingRules + an audit JSON (undo data) only when there are non-empty subjects to seed; it will **not** create an empty TitleCasingRules document when none exists. Phase 2 strips only migrated names from podcasts using that audit file. Do not run apply flags against production without explicit approval.

**Run:** `dotnet run --project Console-Apps/MigrateLanguageIgnoredSubjects --` · PATH: `MigrateLanguageIgnoredSubjects`

| Option | Description |
|--------|-------------|
| (none) | Dry-run: log planned language unions and per-podcast strips |
| `--apply-seed` | Phase 1: upsert language ignoredSubjects; write audit JSON |
| `--apply-clear` | Phase 2: clear migrated names from podcasts (requires audit file) |
| `--audit-path` | Audit/undo JSON path (default `./language-ignored-subjects-migration-audit.json`) |

### SeedSupportedLanguages

**Purpose:** Seed LookUps `SupportedLanguagesConfig`. Prefer `--from-r2` when R2 is the authority. Dry-run unless `--apply`. Skips if the document exists unless `--force`.

**Run:** `dotnet run --project Console-Apps/SeedSupportedLanguages --` · PATH: `SeedSupportedLanguages`

| Option | Description |
|--------|-------------|
| `-a, --apply` | Write the document; without this flag, report only |
| `--from-r2` | Build from current R2 `languages` object instead of `CreateDefault()` |
| `-f, --force` | Overwrite an existing LookUps document |

### FindDuplicateEpisodes

**Purpose:** Find (and optionally fix) duplicate episodes.

**Run:** `dotnet run --project Console-Apps/FindDuplicateEpisodes --` · PATH: `FindDuplicateEpisodes`

| Option | Description |
|--------|-------------|
| `-n, --not-dry-run` | Execute deletes/updates (default dry-run) |
| `--delete-no-diff` | Delete pure duplicates with no meaningful field diffs (backs up under `dedupe-episodes/`) |
| `-v, --verify-deduplication` | Verify outcomes from backup files against Cosmos |

---

## Search index

### CreateSearchIndex

**Purpose:** Create / tear down Azure AI Search index, data source, and indexer; optionally run the indexer.

**Standard layout (fits the Free tier: 3 data sources / 3 indexers / 3 indexes):** one index, `cultpodcasts`, fed by three pull indexers: episodes (`--datasource` / `--indexer`, e.g. `cultpodcasts-ds` / `cultpodcasts-indexer`), TV show episodes (`<index>-tvshowepisode-ds` / `-indexer`) and news reports (`<index>-newsreport-ds` / `-indexer`). **Films have no pull indexer**; [FilmSearchPusher](#filmsearchpusher) pushes them by Cosmos `_ts`. Any run that sets up the siblings deletes a leftover `<index>-film-ds` / `<index>-film-indexer` pair from earlier versions.

**Run:** `dotnet run --project Console-Apps/CreateSearchIndex --` · PATH: `CreateSearchIndex`

| Option | Description |
|--------|-------------|
| `-i, --index` | Index name |
| `-t, --teardown-index` | Tear down index. Always tears down and recreates the TvShowEpisode and NewsReport sibling datasources and indexers too (with or without `--all-playables`), because the deleted index held their documents; with `-r`, the siblings are run as well. Film documents are not restored by this; run `FilmSearchPusher` afterwards (it sees the empty index and pushes every film) |
| `--update-existing` | Keep index; upsert Cosmos datasource SQL from current `SearchEncodedKeys`. With `--all-playables`, also CreateOrUpdate sibling datasources and indexers. Does not copy `episodeTitle` / `podcastName` / `episodeDescription` onto a new index. **Not** a recreate |
| `--all-playables` | CreateOrUpdate the TvShowEpisode and NewsReport datasources and indexers on the same index **without a teardown** (adds them to an index that has only the episode pair), and delete a leftover Film pair. Works with a fresh run and with `--update-existing`. With `--run-indexer`, each sibling is run through the same retry monitor as `--indexer`. With `--update-existing --reset-indexer`, each sibling indexer is reset too. A teardown or `--all-playables` stops before changing anything when the service allows fewer than three data sources or indexers |
| `--reset-indexer` | With `--update-existing` + `--indexer`: reset pull high-water mark (slow on free tier; prefer `Index --reindex-search` for spot fixes) |
| `-d, --datasource` | Data-source name |
| `-x, --indexer` | Indexer name |
| `-r, --run-indexer` | Run the indexer. With `--all-playables`, also run each sibling indexer |
| `-m, --run-indexer-max-attempts` | Max rerun attempts on timeout (default `10`) |
| `-p, --run-indexer-poll-seconds` | Poll interval seconds (default `10`) |
| `-b, --not-break-on-duplicates` | Do not break on duplicates (default `true`) |
| `-w, --run-indexer-max-wait-seconds` | Max wait per run before retryable stall (default `200`) |

After adding a streaming plugin (see add-streaming-service skill §8):

```powershell
CreateSearchIndex --update-existing --index cultpodcasts --datasource cultpodcasts-ds
Index --reindex-search -n "<PodcastName>"
```

`--update-existing` is also how a new `EpisodeSearchRecord` field reaches the live index without a teardown (for
example the film `trailers` field, see [docs/film-trailers.md](../docs/film-trailers.md)).

Add the scheduled TV and news indexers to the existing index (no teardown; they first run at the next :15 / :45, or add `--run-indexer` to run now):

```powershell
CreateSearchIndex --index cultpodcasts --all-playables
```

Full rebuild (for example after changing `Constants.DescriptionSize`), with the Hourly indexer paused, then put films back:

```powershell
CreateSearchIndex --index cultpodcasts --datasource cultpodcasts-ds --indexer cultpodcasts-indexer --teardown-index --run-indexer
FilmSearchPusher
```

`--transient-playables` (one-at-a-time TV / Film / News loads) was removed: TV and news are now permanent indexers, and a transient Film indexer would need a fourth data source on the Free tier.

### FilmSearchPusher

**Purpose:** Push film search documents from the Cosmos `Films` container into the search index, in place of a Film pull indexer (the Free tier's three data sources are used by episodes, TV and news). Run locally, once a day.

**Why this exists / do not remove (Jon, 12 Nov 2026):** the Azure AI Search tier limits data sources (3 on Free), and episodes, TV show episodes and news reports use all three, so films have no pull indexer. This console, with the `FilmSearchPush` library (`RedditPodcastPoster.EntitySearchIndexer/FilmSearchPush`) and the `FilmSearchPushWatermark` store, is the **only bulk path** that gets films into search, for example after an index rebuild (`CreateSearchIndex --teardown-index`) and for `--full` orphan-film cleanup. Curator saves only push one film at a time. **Do not remove until search moves off Azure AI Search to Cloudflare D1 and films are indexed there (interim: schedule the film push, #1408).** Rule: [`.cursor/rules/film-search-pusher-keep.mdc`](../.cursor/rules/film-search-pusher-keep.mdc).

**Run:** `dotnet run --project Console-Apps/FilmSearchPusher --` · PATH: `FilmSearchPusher`

| Option | Description |
|--------|-------------|
| `--full` | Push every film and delete `contentKind eq 'Film'` documents whose film no longer exists in Cosmos (hard deletes leave no `_ts`; orphans are found from Cosmos live ids via `not search.in` / set difference, then each is re-read before deletion so a film created mid-run is kept), ignoring the watermark |
| `-n, --dry-run` | Read and plan only: logs what would be pushed and deleted. No search writes, no watermark save |
| `-b, --batch-size` | Documents per index request, 1–1000 (default `500`) |

How it works:

- **Incremental (default):** reads films with `_ts >=` the saved watermark (the boundary second is re-pushed so a film saved later in that second is not missed), merge-or-uploads each document built by `CataloguePlayableSearchDocument.For(Film)` (the curator edit's document, description cut to `Constants.DescriptionSize`), and deletes the document of any film marked removed.
- **Becomes a full push** when `--full` is given, when no watermark has been saved, or when the index holds no film documents (straight after a teardown).
- **Watermark:** the `FilmSearchPushWatermark` singleton in Cosmos `LookUps` (`highWaterMark` = highest film `_ts` pushed, plus `updatedUtc` and last-run counts). It advances only after every push and delete succeeded, so a failed incremental run is retried; a failed full run (failed documents or a request that throws part-way) clears it, so the next run is full again. Exit code `1` on any failure.
- Curator film edits and Move to film still push their document straight away; this run catches anything else (index rebuilds) within a day.

```powershell
FilmSearchPusher --dry-run   # what would change
FilmSearchPusher             # daily incremental push
FilmSearchPusher --full      # push all films and remove orphaned film documents
```

### D1SearchReconcile

**Purpose:** Reconcile the Cloudflare D1 search index with Cosmos (SP-2.2, [#1322](https://github.com/cultpodcasts/RedditPodcastPoster/issues/1322)), and do the **initial backfill**. Same code as the Indexer's weekly `D1SearchReconcile` timer, without the function's 5-minute limit. **Dry run unless `--write`.**

**Run:** `dotnet run --project Console-Apps/D1SearchReconcile --` · PATH: `D1SearchReconcile`

| Option | Description |
|--------|-------------|
| `--write` | Patch the index `api:Endpoint` points at. Without it, the run reads D1's inventory and Cosmos and reports, and writes nothing |
| `--allow-drift` | With `--write`: patch even above `d1Search:Reconcile:DriftThreshold` (default 5%). For the initial backfill (D1 empty) or a deliberate repair |
| `--full` | Compare the whole catalogue with D1, ignoring the last-reconciled watermark. The weekly Indexer timer always does this. Without `--full`, a run after a successful `--write` only reads playables (and every episode of a podcast) whose Cosmos `_ts` is at or after that watermark |
| `--rebuild` | With `--write` (and without `--allow-drift` or `--full`): rebuild the whole index from Cosmos into new tables, swap them in, check them (integrity, sample searches, a full reconcile) and drop the old index; any failed check swaps the old index back (SP-2.3, [#226](https://github.com/cultpodcasts/Api/issues/226)). For drift or corruption, on demand only. Run it again to resume or clean up an interrupted rebuild. See `docs/search-platform/sync-and-replication.md` |

**Config:** It uses the same user-secrets store as every other console, so the Cosmos settings, `api:Endpoint`, `auth0client:Domain` and `auth0client:Audience` are already there. User secrets are only for secrets: add `d1Search:ClientId` and `d1Search:ClientSecret` (the prod `search-index-writer` client). The console reads only local user secrets and its own `appsettings.json`; it never reads Key Vault. Non-secret defaults (the reconcile drift threshold, and any others) live in `Console-Apps/D1SearchReconcile/appsettings.json` (`d1Search:Reconcile:DriftThreshold`, default 5%; `d1Search:Rebuild:Tolerance`, `d1Search:Rebuild:MaxShrink` and `d1Search:Rebuild:SampleQueries` for `--rebuild`). `publish-console-apps.ps1` copies that file to `artifacts\tools\D1SearchReconcile.appsettings.json`; the exe loads both `appsettings.json` and `D1SearchReconcile.appsettings.json` from its own directory, so it works when run from `artifacts\tools`. `d1Search:Enabled` is the Functions switch only (`d1SearchProductionEnabled` in bicep, default false); the console does not require it and stays dry unless `--write`. The run prints the index host and whether it writes before it starts. While it runs, the console shows a Spectre.Console progress bar with the same columns as CosmosDbDownloader and CultPodcasts.DatabasePublisher (description, bar, percentage, elapsed, remaining time / ETA, spinner). A Starting task is shown while the host resolves the Cosmos client, then Catalogue starts at "waiting for first page" with a known total (from a container count on a full scan) and updates on the first item and every ten after that (not only every hundred), Inventory shows authenticating and a running page count, and a `--write --full` upsert task also shows how far the second Cosmos catalogue pass has scanned (an incremental write sends the window's already-built documents). The Indexer's weekly timer always does a full compare and has no console UI. This console sets the writer's (and HttpClient) log level to Warning so per-batch Information lines do not overwrite the bar; the Functions still log those lines. Log lines that do pass the filter (warnings and errors) are held while the bar is live and written to standard error once it has finished, so they are never drawn over the bar ([#1475](https://github.com/cultpodcasts/RedditPodcastPoster/issues/1475)). After the bar, a `Scan:` line says which scan ran: `full scan (--full)`, `full scan: no watermark yet` (the first run; the first successful `--write`, including one that finds nothing to change, saves the watermark), or `incremental from _ts … (… UTC)`. Exit code `1` when the sync is not configured, the run fails, or it is refused for drift.

How it works: it pages the index's `{ id, modifiedAt }` inventory (`GET /search/admin/docs/inventory`) and compares that with Cosmos. After a successful `--write` it stores a last-reconciled watermark (a LookUps singleton; the next incremental run reads playables with `_ts >=` that value, plus every episode of a podcast whose `_ts` is in the same window, and re-reads the boundary second so a document saved later in that second is not missed). An episode document's `modifiedAt` is always the **episode's** own `_ts`, never the podcast's: podcasts are saved for bookkeeping far more often than their indexed fields change, and a podcast `_ts` there made 58,187 unchanged documents look stale ([#1475](https://github.com/cultpodcasts/RedditPodcastPoster/issues/1475)). An episode read only because its podcast changed counts as stale only when the podcast's name or search terms no longer match the episode's projection (`D1SearchEpisodeParentProjection`), and is then re-sent with its unchanged `modifiedAt` (the Worker applies an equal one). A first run, or `--full`, still streams the whole catalogue; a cheap container `Count()` gives the catalogue bar a total so it is determinate. Incremental missing/stale are taken from the window; orphans are found with a cheap eligible-id projection against the inventory, not a second document build of everything. With `--write`, if the drift is within the threshold or `--allow-drift` is set, a full run streams Cosmos again and upserts only the missing and stale documents (100 per request); an incremental write sends the documents already built in the window. Then the orphans are deleted (1000 per request). The watermark advances only after a successful `--write` (patched or already in sync). Writes are idempotent; a stopped run can just be run again.

```powershell
D1SearchReconcile                            # incremental dry run (full, the first time)
D1SearchReconcile --full                     # full catalogue dry run
D1SearchReconcile --write                    # incremental write once a watermark exists
D1SearchReconcile --write --allow-drift      # initial production backfill: Jon's call
D1SearchReconcile --write --full             # weekly-style full write from the console
D1SearchReconcile --rebuild --write          # rebuild, check, then drop or swap back: Jon's call
```

### DeleteSearchDocument

**Purpose:** Delete a document (or all episodes for a podcast) from the search index.

**Run:** `dotnet run --project Console-Apps/DeleteSearchDocument --` · PATH: `DeleteSearchDocument`

| Option / value | Description |
|----------------|-------------|
| `<document-id>` | Required GUID (episode document, or podcast id with `-p`) |
| `-p, --podcast` | Delete all episodes for the given podcast id |

### AddSubjectToSearchMatches

**Purpose:** Add a subject to episodes matching a search query (the search is limited to `Episode` documents; the index also holds TV show episodes, films and news reports, which are left alone).

**Run:** `dotnet run --project Console-Apps/AddSubjectToSearchMatches --` · PATH: `AddSubjectToSearchMatches`

| Option / value | Description |
|----------------|-------------|
| `<query>` | Required search query |
| `[throttle]` | Max episodes to update (default `5`) |
| `-s, --add-subject-when-not-subject-match` | Add subject for any search hit (bypass subject match) |
| `-n, --not-whole-term` | Do not treat query as a quoted term |
| `-d, --dry-run` | Do not persist |

---

## Discovery scoring and training

### DiscoveryScoreBackfill

**Purpose:** Score discovery documents (all unprocessed, or specific ids).

**Run:** `dotnet run --project Console-Apps/DiscoveryScoreBackfill --` · PATH: `DiscoveryScoreBackfill`

| Option | Description |
|--------|-------------|
| `-a, --all-unprocessed` | Score all unprocessed discovery documents |
| `-d, --document-ids` | Comma-separated discovery document GUIDs |
| `--dry-run` | Score/analyze without saving to Cosmos |
| `--evidence-path` | Path for markdown evidence report |

### DiscoveryTrainingExport

**Purpose:** Export discovery training CSV from a CosmosDbDownloader export (or analyze existing CSVs).

**Run:** `dotnet run --project Console-Apps/DiscoveryTrainingExport --` · PATH: `DiscoveryTrainingExport`

| Option | Description |
|--------|-------------|
| `-e, --export-path` | Root folder of a CosmosDbDownloader export |
| `-o, --output-path` | CSV output folder (default `<export-path>/analysis`) |
| `-a, --analyze-only` | Skip export; analyze existing CSVs |
| `--analysis-path` | Folder with `discovery-results.csv` (analyze-only override) |

### DiscoveryTrainingTrain

**Purpose:** Train discovery scoring model from `discovery-results.csv`.

**Run:** `dotnet run --project Console-Apps/DiscoveryTrainingTrain --` · PATH: `DiscoveryTrainingTrain`

| Option | Description |
|--------|-------------|
| `-c, --csv-path` | Path to `discovery-results.csv` (required) |
| `-o, --output-path` | Model bundle output directory (required) |
| `-m, --onnx-model-directory` | MiniLM ONNX + vocab dir (default `<output-path>/onnx`) |
| `--max-rows` | Limit rows for a quick training run |
| `--target-recall` | Share of accepted results the hide threshold must keep visible, chosen on the calibration slice (default `0.97`) |
| `--threshold` | Fixed hide threshold; overrides `--target-recall` |
| `--include-hidden-rejects` | Also train on rejected results the scorer auto-hid (excluded by default: no curator saw them) |
| `--skip-download` | Skip ONNX download if files exist |

Rows are split by discovery run (a whole run stays in one slice): train 70%, calibration 10%, test 20%. Show accept rates are computed point-in-time from earlier runs only and smoothed toward the training accept rate. The LightGBM score is Platt-calibrated, so `acceptProbability` estimates the real accept rate. Output: model zip, manifest (feature version 2, `ModelVersion` like `2.20261023T2130Z`, chosen threshold), `show-accept-rates.csv` and `training-metrics.txt` (precision and recall by threshold, plus shows with no history). Export a fresh CSV first: it needs the `episodeDescription` and `autoHidden` columns. <!-- pragma: allowlist secret -->

---

## Cosmos and public data

### CosmosDbDownloader

**Purpose:** Download Cosmos containers (podcasts, episodes, subjects, discovery, push subscriptions, LookUps, title-casing rules, people, films, TV shows/episodes, news organisations/shows/reports, staged submissions, discovery submissions, file-key claims) to local JSON files.

LookUps are written under `lookups/` via typed getters (elimination terms, discovery schedule, supported languages, homepage cache, YouTube quota/state, plus legacy KnownTerms if still present). Title-casing known terms live in the TitleCasingRules container (`titlecasing/`), not LookUps.

**Parallelism:** Selected containers download concurrently (`Task.WhenAll`). Large containers (podcasts/episodes) use a single Cosmos feed reader plus bounded parallel disk writers (4–16, based on CPU). Progress uses Spectre.Console multi-task bars (`ProgressTask.Increment` is safe across writers).

**Run:** `dotnet run --project Console-Apps/CosmosDbDownloader --` · PATH: `CosmosDbDownloader`

| Option | Description |
|--------|-------------|
| `--only a,b,…` | Download only these containers (default: all) |
| `--skip a,b,…` | Skip these containers (cannot combine with `--only`) |
| `-o, --overwrite` | Replace existing local JSON files (default: fail if a file already exists) |

Container names: `podcasts`, `episodes`, `lookups`, `titlecasing`, `subjects`, `discovery`, `pushsubscriptions`, `people`, `films`, `tvshows`, `tvshowepisodes`, `newsorganisations`, `newsshows`, `newspodcasts`, `newsreports`, `stagedsubmissions`, `discoverysubmissions`, `filekeyclaims`. Canonical names and most aliases (`title-casing`, `push`, `person`, `film`, `tvshow`, `tv-show`, `newsorganisation`, `newsshow`, `newsreport`, `staged`, `discoverysubmission`, `filekeyclaim`, …) select **one** container. Family aliases expand to parent plus playable: `tv` → `tvshows` + `tvshowepisodes`; `news` → `newsorganisations` + `newsshows` + `newspodcasts` + `newsreports`. Film has no parent, so `film` is films only. `--only` / `--skip` apply that resolved set. Catalogue folders: `film/`, `tvshow/`, `tvshowepisode/`, `newsorganisation/`, `newsshow/`, `newspodcast/`, `newsreport/`, `stagedsubmission/`, `discoverysubmission/`, `filekeyclaim/`.

**Every durable container is backed up (#1765).** `FileKeyClaims` downloads all rows (committed permanent claims plus any live uncommitted leases; partition key `/id`, files named from the claim id with `:` replaced by `_`). Claim file names cannot collide today (every id has the single `filekey:` prefix and a lowercased key that already passes the file-name check), but if that changed, `--overwrite` would overwrite silently where a normal run fails. File-name sanitising replaces the Windows-invalid characters on every OS, so names are the same on Linux and Windows. Its row count is not yet known to be small: it grows with the catalogue (ADR 0005), so check its size before a first full run. `DiscoverySubmissions` are durable audit records (no ttl) and are backed up.

**Excluded containers (transitory), with reasons.** `CosmosContainerBackupCatalogue` lists every configured container as downloadable or excluded, and a business-rules test fails when a newly configured container is neither:

| Container | Why it is not downloaded |
|-----------|--------------------------|
| `Activity` | Run bookings with a 2 day (initiate) or 7 day (complete) ttl; an operational run log |
| `EpisodeLookupMisses` | Index-miss cache (#1558), rebuilt by indexing |
| `ParentKindTransferJobs` | Curator job status with a 7 day ttl (#1665) |
| `ParentMergeJobs` | Merge job status with a 7 day ttl (#1921); the saved rows are in `ParentMergeBackups`, which is downloaded |
| `BacklogConfirmJobs` | Backlog-confirm job status with a 7 day ttl (#1668) |
| `DiscoveryIdentityHolds` | Discovery identity holds with a 30 day (open) / 7 day (finished) ttl (#1703) |
| `IndexPreviewHandoffs` | Ephemeral preview hand-off with a 10 minute ttl (#1656) |
| `StagedSubmissionClaims` | 120 second per-URL claim leases (#1698), excluded by design |

```mermaid
flowchart LR
  tv["--only/--skip tv"] --> tvs[tvshows]
  tv --> tve[tvshowepisodes]
  news["--only/--skip news"] --> no[newsorganisations]
  news --> ns[newsshows]
  news --> np[newspodcasts]
  news --> nr[newsreports]
  film["--only/--skip film"] --> films[films]
```


Examples:

```text
CosmosDbDownloader
CosmosDbDownloader --only lookups,titlecasing
CosmosDbDownloader --only lookups,titlecasing --overwrite
CosmosDbDownloader --skip episodes,discovery,pushsubscriptions
```

### CosmosDbUploader

**Purpose:** Upload local JSON entity files back into Cosmos. No CLI flags — runs the full upload. Expects `lookups/` from a current downloader run (falls back to legacy singleton files if that folder is missing).

**Run:** `dotnet run --project Console-Apps/CosmosDbUploader` · PATH: `CosmosDbUploader`

### CultPodcasts.DatabasePublisher

**Purpose:** Publish the public JSON database from Cosmos into the current directory, one file per live item:

| Kind | File key | Content |
|------|----------|---------|
| Podcast | `{slug}` | podcast with its episodes |
| TV show | `tvshow-{slug}` | show with its episodes |
| News organisation | `news-{slug}` | organisation with its reports |
| Film | `film-{slug}` | the film itself (no children) |

Removed items and removed episodes or reports are not published. A show, organisation or podcast with no episodes or reports at all gets no file; one whose episodes or reports are all flagged removed still gets a file with an empty list, exactly as podcasts always have (the check counts rows, removed or not). The podcast file shape and bytes are unchanged (pinned by a golden rule test). Children of TV shows and news organisations are listed newest first with ties broken by id, so the files do not change between runs; podcast episodes keep their existing ordering.

The TV show, news and film files differ from the podcast file on purpose:

- `release` is always a string that keeps the catalogue precision: `2019`, `2019-05-01` or `2019-05-01T12:00:00Z`. Podcast episodes always carry a full date-time.
- `urls` is a map of catalogue service key to url for every service the item has (`spotify`, `apple`, `youtube`, and the streaming keys such as `bbcIplayer`, `bbcSounds`, `internetArchive`, `netflix`). Podcast episodes keep their fixed object (`spotify`, `apple`, `youtube`, `internetArchive`, `bbc`), where BBC iPlayer and BBC Sounds share the single `bbc` key.

**A release keeps the text of the previous publish when it is the same instant.** A date-time is written with a trailing `Z` when its value is UTC and without one when it is not, and the same release has been stored both ways over the life of the catalogue, so formatting every release afresh would rewrite thousands of unchanged lines. A file therefore only changes for a real change:

- **Kept:** an episode (or report) that is in the previous file with the same id, where the previous `release` and the new one are both full date-times (`yyyy-MM-ddTHH:mm:ss`, optionally with up to seven fractional digits and a `Z` or `+hh:mm` offset) for the same UTC instant, keeps the previous text exactly: `2026-08-17T00:00:00` stays `2026-08-17T00:00:00`, and `2026-08-17T10:30:15Z` stays as it is. Instants are compared as UTC, with text that has no zone read as UTC, so an offset or a different number of fractional digits is the same instant too.
- **Not kept:** a different instant, an episode that is new to the file, or a previous text that is not a full date-time in that shape (a year, a bare date such as `2019-05-01`, words, an impossible date, a number, null) is written as it would be without a baseline: for a podcast episode the instant with a trailing `Z`, for a TV show episode or news report the catalogue's own precision. A year or a bare date is never held against a date-time, so a catalogue release that gains a time of day is published with it.
- **The baseline:** the previous publish's file with the same file key and the same id or, for a file that is moved first (a rename, or a podcast that became a TV show or news organisation), the file it is moved from. A file with a different id is not used, and a new file has no baseline. This applies to podcast episodes, TV show episodes and news reports; a film is a single item with no previous text of its own.
- **Reading:** the texts are read once, together with the baseline files at the start of the run, and are only ever read. A file that cannot be read at all (locked, no access) stops the run before anything is planned or changed, like any unreadable file in the folder (exit code 2); a file that is not JSON of the expected shape has no id, so the plan treats it as an unexplained removal (see the list below) that must be accepted knowingly.

**Catalogue read:** each parent kind is loaded once with a full `GetAll()` (not a slim `GetAllBy` projection). Cosmos LINQ projections of id/fileKey/name/removed are valid when expressed as member-init into a mutable type (#1042), but the file build still needs the parent bodies; measured projected+full RU was higher than one full read, so the publisher keeps the single full read.

**The output folder is the baseline.** Run the publisher in the folder that holds the previous publish (the PublicDatabase checkout) and do not clear it first. Before touching any file it reads every top-level `*.json` there, reads the catalogue once, checks every file key and id, and plans the whole run:

- a file whose item is still published under the same key and id is replaced in place;
- a file whose item moved to another file name is **moved** to that name first (`File.Move`, no git needed) and then overwritten with the new content: a renamed podcast, a podcast transferred to a TV show (`tvshow-{slug}`) or news organisation (`news-{slug}`) with the same id, and a podcast whose only episode became a film (`film-{slug}`, found because the film takes the episode's id, which is listed in the old file). Each move is logged and listed in the migration manifest (below). A podcast whose episodes all became several films has its file deleted and the films created, with no move; a move never overwrites an existing file. A podcast file where only some of its episodes became films is not treated as migrated: the others are not accounted for, so it is unexplained (the message says how many) until accepted;
- a file whose item is flagged removed is deleted;
- any other file that would stop being published is **unexplained**: the item is gone from Cosmos (including a podcast file where only some episodes became films), still exists but has nothing to publish, has been replaced by another item under the same key (so two items swapping keys is unexplained too), or the file has no readable id. If there is any, nothing is written, moved or deleted, the list is printed and the run exits with 1. File keys are compared exactly, so a key that differs from the existing file only by case is a delete and a create;
- new files are created; only planned files are ever created, replaced, moved or deleted.

**Nothing is touched until all content is built.** After planning, every new file is first built from Cosmos into a staged `{key}.json.tmp` next to its target (same folder, so the final step is a rename), and the folder is checked to be unchanged since it was read (the same set of `*.json` files, each with the same length and last-write time; contents are not hashed). If `--migrations-out` was given, the manifest is written at this point too. Only then are the deletions and moves applied and each staged file swapped in. A Cosmos failure, an unwritable manifest path, or a folder that changed meanwhile, therefore leaves the folder exactly as it was (staged files are removed again; exit 3, or 2 for the changed folder). If the process dies while applying, the folder may be partly updated and the unswapped `*.json.tmp` files remain: the next run refuses (exit 2) and names them; check `git status`, then run again with `--discard-staging`, and the plan is made again from whatever the folder now holds. Repeat only the `--accept-removal` values whose files still exist: a file the first run already deleted is gone, so repeating its value blocks the run as an unused acceptance. Keep the first run's migration manifest (use a different `--migrations-out` path for the re-run): the re-run only knows what is left to do and writes the manifest of that. One window: a podcast whose only episode became a film is moved to the film's name before the film is swapped in, and that file still carries the podcast's id until then; if a crash lands exactly there, the next run reports it as replaced by another item, and `--accept-removal film-{slug}` resolves it.

Git only sees the final tree and pairs an old and a new file by content similarity, however the new file got its name, so a move and a delete plus create are paired identically and there is no guarantee either way: a large change in content is recorded as a delete and an add. The move, the log and the manifest exist so the publisher can state exactly which file became which.

**Migration manifest.** With `--migrations-out <path>` a successful publish writes `{ "version": 1, "migrations": [ { "id", "newId", "oldFile", "newFile", "kind", "reason" } ] }` there (indented, sorted by old then new file; an empty list when there were none; written after the content is staged and before the folder is changed, so it states what the plan intended even if applying then fails, and an unwritable path fails the run with the folder untouched; never when the plan is blocked). `oldFile` and `newFile` are file names relative to the output folder, `id` is the old file's item id, `newId` the new file's (a film has its episode's id), `kind` is the new kind (`podcast`, `tvShow`, `newsOrganisation`, `film`) and `reason` is `renamed` or `migrated`. It lists every renamed or migrated file the plan acted on, including one deleted rather than moved because its target already existed, and one entry per film for a podcast that became several. A tool can check each entry against `git diff --cached -M --name-status` after `git add -A` to report whether git saw a rename. The path must be outside the output folder (otherwise the run fails with exit 2 before changing anything), so the manifest can never be committed with the data; with no `--migrations-out` none is written. The check resolves symbolic links, junctions, short names and case for the parts of the path that exist; it does not see a link created after the check or a hard link to a file.

| Option | Description |
|--------|-------------|
| `--initial` | There is no previous publish: the output folder holds no published files. Required for a first publish; an empty folder without it is refused (exit 2), and `--initial` with files present is refused too. |
| `--accept-removal <file key or id>` | Repeatable. Accept one unexplained removal after checking it: that file is deleted and the run continues. An accepted value that matches no unexplained removal blocks the run, so a stale flag is not ignored. |
| `--discard-staging` | Delete the `*.json.tmp` files an interrupted run left in the output folder before running. Without it, their presence refuses the run (exit 2). |
| `--migrations-out <path>` | Write the migration manifest (above) to this path before the folder is changed. Must be outside the output folder. |
| `--use-v2` | Ignored (legacy). |

Exit codes: `0` published; `1` the data cannot be published consistently (a file-key or id problem, or unexplained removals, in which case nothing was changed); `2` the arguments or the output folder are unusable (a missing folder, one wrongly empty or populated, a `--migrations-out` path inside it), or staged files from an interrupted run are present (nothing was changed); `3` an unexpected failure (for example Cosmos or the disk): the folder is unchanged unless the message says it may be partly updated, in which case run `git status` and then `--discard-staging`.

The check works on whole files by key and id (and on episode ids to recognise a podcast that became a film). It does not compare file contents and never blocks on a child: an episode, TV show episode or news report that disappears from inside a file that is still published is treated as **deleted in Cosmos** (the source of truth; hard deletes such as removing a duplicate batch are deliberate), and the file is simply published without it ([#1044](https://github.com/cultpodcasts/RedditPodcastPoster/issues/1044), Jon, 20 Dec 2026). The baseline reads the ids of every `episodes` and `reports` entry in every file, and after staging the summary prints, for a published run, the number of vanished children, each file whose child count changed (`before -> after`) and every vanished child id with its file. A child that is published in any other file (an episode that became a film keeps its id) has moved and is not listed. Two live films with the same title would share `film-{slug}.json`; the run fails naming both films, and one must be given a different stored `fileKey` in Cosmos (the policy for choosing one is tracked in cultpodcasts/RedditPodcastPoster#1041).

**Run:** `dotnet run --project Console-Apps/CultPodcasts.DatabasePublisher` · PATH: `CultPodcasts.DatabasePublisher`

#### `update.ps1`: publishing into the PublicDatabase repo

`CultPodcasts.DatabasePublisher/PublicDatabaseScripts/update.ps1` is the script that publishes the public database into the PublicDatabase repo (it replaced the old script that deleted every `*.json` first; the publisher now needs those files as its baseline). **The copy in this repo is the source of truth.** The script works on the folder it sits in, so it runs from a copy in the root of the PublicDatabase checkout:

```powershell
Copy-Item <RedditPodcastPoster>\Console-Apps\CultPodcasts.DatabasePublisher\PublicDatabaseScripts\update.ps1 <PublicDatabase>\update.ps1
```

**The PublicDatabase copy must be refreshed by copying again after every change to the script here.** On every run the script compares its own content (line endings ignored, since the repo stores LF and a Windows checkout has CRLF) with the script at the checked-out `HEAD` of the `-SourceRepo` clone and warns when they differ, so a stale copy is spotted without relying on anyone bumping a number; pull the clone first to compare with the latest `main`. The check only warns, and says so when it cannot compare (no clone, or no script at its `HEAD`). The `$ScriptVersion` line is a human-readable label printed at the start (`update.ps1 version X`); bump it with each change. Edit the script here, never in PublicDatabase.

The script refuses to run from anywhere but the root of a git checkout that is not inside the `-SourceRepo` clone, so running the source copy here, or a copy in a sub-folder, stops at once with a message pointing back to this section.

Before running it, publish the exe from a RedditPodcastPoster checkout that has the change you want: `pwsh scripts/publish-console-apps.ps1 -App CultPodcasts.DatabasePublisher` (to `artifacts\tools`). The script finds the exe and the clone through `-SourceRepo` and refuses an exe built before `--migrations-out` existed, by looking its commit up in that clone; `-PublisherExe` points it at an exe somewhere else, such as a temporary publish of a branch. The default `-SourceRepo` is a per-machine convention, not a requirement: with the checkout at `<repos>\PublicDatabase` it is `<repos>\cultpodcasts\RedditPodcastPoster` (a `cultpodcasts` folder beside the PublicDatabase checkout that holds the clone). Pass `-SourceRepo` when the clone is elsewhere. Relative `-SourceRepo`, `-WorkFolder` and `-PublisherExe` values are resolved against PowerShell's current location.

The script is written for and tested with PowerShell (Windows PowerShell 5.1 and pwsh 7) on Windows. It builds paths with `Join-Path` and compares file keys case-sensitively, but pwsh on Linux or macOS is untested.

```powershell
.\update.ps1                                  # preview (the default): the repo is not touched
.\update.ps1 -AcceptRemoval <id|file key>,... # after checking each unexplained removal the preview listed
.\update.ps1 -Apply                           # copy the result in, stage, check renames, commit LOCALLY (never pushes)
.\update.ps1 -Apply -CommitDate 2026-10-19    # commit message 'New episodes 19 October 2026' (default: today)
#   ... review the commit (git show --stat HEAD); undo it with git reset --keep <sha printed by -Apply> ...
.\update.ps1 -Push                            # push the reviewed commit(s), after the upstream checks below
```

A commit and a push never happen in the same run: a local commit can be undone, a push cannot. `-Apply` and `-Push` together are refused. `-SkipPush` (version 1.1) is gone, because `-Apply` no longer pushes; passing it fails at parameter binding rather than quietly meaning something else.

```mermaid
flowchart LR
    P["update.ps1<br/>(preview)"] -->|review the lists,<br/>the work folder| A["update.ps1 -Apply<br/>(local commit)"]
    A -->|review: git show --stat HEAD| R{happy?}
    R -->|no| U["git reset --keep pre-sha<br/>(repo as before)"]
    R -->|yes| S["update.ps1 -Push<br/>(checks, then push)"]
```

- **Preview** copies the repo's top-level `*.json` into a sibling working folder (`-WorkFolder`, default `..\PublicDatabase-publish`), runs the publisher there (it is the baseline, so nothing is deleted first) and prints what would be created, replaced, moved and deleted. It writes `PublicDatabase-publish.report.txt` (added, removed and changed files) and `PublicDatabase-publish.migrations.json` next to the working folder and, for each migration in the manifest (renamed, or moved to a TV show, news organisation or film), says whether git would see a rename or a delete plus an add. The repo's files, index and objects are not touched. A refused publish (exit 1) stops with the reason and a ready-to-paste `-AcceptRemoval` line per unexplained removal. If the checkout has modified or untracked top-level `*.json`, the preview warns: the added/removed/changed lists compare with the working-tree files but the git rename view compares with `HEAD`, so they can disagree (and `-Apply` would refuse).
- **`-Apply`** first checks, before anything is copied: nothing staged and no modified or untracked top-level `*.json`, and a checked-out branch (not a detached `HEAD`). It records `HEAD` as the undo point. It then publishes afresh (so it can differ from the preview if the data changed), copies the result into the repo, stages only the top-level `*.json`, re-checks the renames against the manifest, and commits `New episodes <date>` (the date is `-CommitDate`, default today) **locally; it never pushes and does not contact the remote**. After the commit it shows `git show --stat HEAD` and the short stat against the undo point, and prints the review commands, the undo command (`git reset --keep <pre-sha>`, safe because nothing else was staged and the JSON was clean, and `--keep` refuses rather than discard unrelated edits such as `update.ps1` itself) and the next step (`.\update.ps1 -Push`). If the copy, the staging or the commit fails part way (an `index.lock`, no `user.name`/`user.email`, a hook), it prints how to put the repo back before rethrowing: `git reset --keep <pre-sha>` if a commit was made, otherwise `git restore --source=HEAD --staged --worktree -- ':(glob)*.json'` and `git clean -f -- ':(glob)*.json'`.
- **`-Push`** is a separate run after the commit has been reviewed. It does not run the publisher or need the exe. It refuses if anything is staged or a top-level `*.json` is modified or untracked, if `HEAD` is detached, or if the branch has no upstream on a remote. It then runs `git fetch` and refuses if the branch is behind its upstream (printing how to undo the local publish, pull and apply again) or has nothing to push. It shows `git log --oneline @{u}..HEAD` and `git diff --stat -M @{u}..HEAD`, and warns about any commit to be pushed that is a merge, is not a `New episodes ...` commit, or changes anything other than top-level `*.json`; with any such warning it asks `Push anyway? [y/N]` and refuses unless the answer is yes. Finally it pushes explicitly with `git push <remote> HEAD:<upstream branch>` (never a bare `git push`).
- It needs `git` and the publisher's own Cosmos access (the publisher reads its secrets as it always has).
- **Publisher exit codes** stop the run, and the repo is not changed (only `-Apply` gets as far as touching it, and only after a `0`):
  - `1`: refused, because the data is inconsistent or an item would vanish unexplained. For a removal you have checked, rerun with `-AcceptRemoval <fileKey or id>`.
  - `2`: unusable arguments or folder.
  - `3`: unexpected failure. The working folder may be partly updated (staged `*.json.tmp` files may remain); it is rebuilt from the repo on the next run.

  The script never passes `--discard-staging`; that flag is for an operator who has looked at the folder.
- **`--initial`** (a publish into an empty folder) is only for a genuine first publish. The weekly script never passes it; the working folder always starts as a copy of the repo's previous publish.
- **`-PublisherExe` and `-SourceRepo`**: pass them when the RedditPodcastPoster clone or the publisher exe isn't in the default place (see above).

#### PublicDatabase repo: README and `.gitignore` (process)

**PublicDatabase changes are never branches or PRs.** Nothing is pushed to the PublicDatabase repo except by Jon. Changes to its README, `.gitignore` or `update.ps1` copy are prepared here, in RedditPodcastPoster. After the next weekly publish has been pushed (`.\update.ps1 -Push` done), Jon commits them straight to PublicDatabase `main` and pushes that commit himself (#1040). Not between `-Apply` and `-Push`: `-Push` would then see a commit that isn't `New episodes ...` and touches files other than top-level `*.json`, and it would warn and ask `Push anyway? [y/N]`. The commit must not touch the top-level `*.json` files, which `-Apply`/`-Push` treat as published data.

Pending (#1040, to apply after the next weekly publish has been pushed):

1. **`.gitignore`:** add `*.json.tmp`. The script publishes outside the repo, so this is only a backstop. An interrupted publisher run inside the checkout leaves staged `{key}.json.tmp` files, and a manual `git add -A` would otherwise commit them.

   ```gitignore
   # Staged files an interrupted publisher run can leave behind (RedditPodcastPoster #1040).
   *.json.tmp
   ```

2. **`README.md`:** the "Weekly update script" section there still describes the old flow (delete every `*.json`, run the publisher with `--use-v2`, `git add -A`, commit and push in one go). Replace that section with:

   ~~~~markdown
   ## Weekly update script

   `update.ps1` runs the weekly publish. Its source of truth is [`Console-Apps/CultPodcasts.DatabasePublisher/PublicDatabaseScripts/update.ps1`](https://github.com/cultpodcasts/RedditPodcastPoster/blob/main/Console-Apps/CultPodcasts.DatabasePublisher/PublicDatabaseScripts/update.ps1) in RedditPodcastPoster. Copy it here again after every change; on every run it warns when this copy differs from the script at `HEAD` of your local RedditPodcastPoster clone (`-SourceRepo`; pull it first to compare with the latest `main`). The script's own help (`Get-Help .\update.ps1 -Full`) has the details.

   It works in three separate runs. The dry run changes nothing in this repo, `-Apply` commits only locally, and only `-Push` pushes:

   ```powershell
   .\update.ps1            # dry run: publish into a working folder and report what would change
   .\update.ps1 -Apply     # the same, then copy the result into this repo and commit LOCALLY (never pushes)
   .\update.ps1 -Push      # after reviewing that commit: push it (does not run the publisher)
   ```

   - The existing `*.json` files in this repo are **not** deleted first. The publisher uses the files it published last time as its baseline. The script copies them into a working folder outside the repo (default `PublicDatabase-publish` beside it, or `-WorkFolder`) and runs `CultPodcasts.DatabasePublisher` there with `--migrations-out`.
   - The script refuses a publisher exe too old to know `--migrations-out` (from before RedditPodcastPoster #1039).
   - It reports the files added, removed and changed, plus the moved files and whether git records them as renames.
   - With `-Apply` it checks the repo is clean, copies the working folder's `*.json` in, stages only the top-level `*.json`, checks the renames against the manifest and commits `New episodes <date>`. It prints how to review the commit and how to undo it.
   - Publisher exit codes stop the run, and the repo is not changed:
     - `1`: refused, because the data is inconsistent or an item would vanish unexplained. For a removal you have checked, rerun with `-AcceptRemoval <fileKey or id>`.
     - `2`: unusable arguments or folder.
     - `3`: unexpected failure. The working folder may be partly updated; it is rebuilt from the repo on the next run.
   - `--initial` (a publish into an empty folder) is only for a genuine first publish. The weekly script never passes it.
   - Use `-PublisherExe` and `-SourceRepo` when the RedditPodcastPoster clone or the publisher exe isn't in the default place.

   To override the date in the commit message:

   ```powershell
   .\update.ps1 -Apply -CommitDate (Get-Date '2026-04-19')
   ```
   ~~~~

Once both are committed to PublicDatabase `main`, remove this "Pending" list and close #1040.

### TvShowEpisodeListDiff

**Purpose:** Read-only dry run of a TV show's TheTVDB episode list against its stored episodes (#1673 slice a): reports aired episodes that exist upstream and are missing from the catalogue. Writes nothing. Rules: [docs/tv-episode-list-diff.md](../docs/tv-episode-list-diff.md).

**Run:** `dotnet run --project Console-Apps/TvShowEpisodeListDiff --` · needs the shared user secrets (Cosmos, `thetvdb`).

| Option | Meaning |
| --- | --- |
| `--tv-show-id <guid,...>` | Shows to diff |
| `--all` | Every non-removed show with a TheTVDB id |
| `--include-specials` | Report season 0 as candidates |
| `--json` | JSON instead of text |

## Ops utilities

### KVWriter

**Purpose:** Create or read shortener (KV) records for episodes.

**Run:** `dotnet run --project Console-Apps/KVWriter --` · PATH: `KVWriter`

| Option | Description |
|--------|-------------|
| `-i, --items` / `-s, --skip` | Batch: take / skip counts |
| `-e, --episode-guid` / `-d, --dry-run` | Single episode shortener create |
| `-r, --read` | Read by short-guid |

### XOAuth2TokenExchange

**Purpose:** One-off move of the X posting account from OAuth 1.0a to OAuth 2.0 (X retires OAuth 1.0a on 1 Jan 2027). Exchanges the configured OAuth 1.0a access token for an OAuth 2.0 user-context token pair and saves it to the LookUps `XOAuth2TokenState` document, where the Indexer, API and Poster refresh it once `twitter:AuthMode` is `OAuth2`. Never prints token values.

**Run:** `dotnet run --project Console-Apps/XOAuth2TokenExchange --` · PATH: `XOAuth2TokenExchange`

| Option | Description |
|--------|-------------|
| *(none)* | Dry run (default): reports which `twitter:*` settings are present (by name only) and the saved pair's expiry, and sends nothing |
| `--execute` | Sends the exchange to `https://api.x.com/2/oauth2/token` and saves the new pair. Each run invalidates the previous OAuth 2.0 pair, so run it once; it refuses while a refresh lease is live |

Needs `twitter:AccessToken`, `twitter:AccessTokenSecret`, `twitter:OAuth2ClientId`, `twitter:OAuth2ClientSecret` (the shared console user secrets, or `RedditPodcastPoster_twitter__*` environment variables) and the usual Cosmos settings.

### XOAuth2Authorize

**Purpose:** OAuth 2.0 PKCE login for the X posting account (confidential client). Saves the user-context token pair to the same LookUps `XOAuth2TokenState` document as `XOAuth2TokenExchange`. This is the only way to obtain or replace that pair after X stops accepting OAuth 1.0a on 1 Jan 2027. Do this before setting `twitter:AuthMode` to `OAuth2` if the exchange console can no longer run. Never prints the code verifier, the authorization code, or token values.

**Run:** `dotnet run --project Console-Apps/XOAuth2Authorize --` · PATH: `XOAuth2Authorize`

| Option | Description |
|--------|-------------|
| *(none)* | Dry run (default): reports which client settings are present (by name only) and the saved pair, and sends nothing |
| `--execute` | Opens the X login (PKCE S256), listens on the loopback redirect for 5 minutes, and saves the new pair. Each run invalidates the previous OAuth 2.0 pair and holds the refresh lease until consent finishes or is abandoned |
| `--redirect-uri` | Loopback redirect registered on the X app. Default `http://127.0.0.1:8739/callback`. Must be `http://127.0.0.1` or `http://localhost`, with a port and no query |
| `--manual` | Do not listen. Print the URL and read a pasted callback URL or code from the console. Use this when the loopback listener cannot start |

Needs `twitter:OAuth2ClientId` and `twitter:OAuth2ClientSecret` (the shared console user secrets) and the usual Cosmos settings. The redirect URI has to be registered under the X app's User authentication settings before `--execute`. Sign in as the posting account. Scopes requested: `tweet.read`, `tweet.write`, `users.read`, `offline.access`.

### ThrowawayConsole

**Purpose:** Ad-hoc scratch tool (currently probes a YouTube video from an Internet Archive-style URL argument). **Excluded from** `publish-console-apps.ps1`.

**Run:** `dotnet run --project Console-Apps/ThrowawayConsole -- <internet-archive-url>`

---

## Related

- Root README — [Useful console apps](../README.md#useful-console-apps) and [Published CLI tools](../README.md#published-cli-tools-path)
- Publish script: [`scripts/publish-console-apps.ps1`](../scripts/publish-console-apps.ps1)
- Optional diagnostic timing: set `TimedHomepagePublisher.EnableDiagnosticTiming` / `TimedEpisodeUpdateService.EnableDiagnosticTiming` so IoC wraps those services and logs `HomepagePublishTiming` / `EpisodeUpdateTiming`.
