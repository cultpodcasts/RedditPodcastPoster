# Discovery Curation API

Guide for UI applications that curate podcast episodes discovered by the automated discovery pipeline. Includes ML scorer fields added in 2026.

**Audience:** front-end / UI agents integrating with the Cult Podcasts API (`api-infra`).

---

## Purpose and workflow

1. **Scheduled discovery** (`discover-infra`) searches Listen Notes, Spotify, YouTube, and Taddy on a timer, enriches candidates, scores each with an accept/reject ML model, and saves a **discovery report** (`DiscoveryResultsDocument`) to Cosmos DB in `Unprocessed` state.
2. **Curator opens the UI**, which calls **GET** to load all pending results across unprocessed reports.
3. **Curator selects** episodes to accept (create/enrich podcast + episode in the catalogue).
4. **UI calls POST** with document IDs and the subset of result IDs to accept.
5. **API submits** accepted items, marks the report(s) **Processed**, sets per-result state (`Accepted` / `Rejected` / `AcceptError`), re-indexes search, and updates public discovery-info counts.

The ML scorer does **not** auto-accept or auto-reject in the API. It **ranks** and **flags** low-confidence items as hidden from the default queue. The human (or UI bulk actions) still decides what to POST as accepted.

---

## Authentication

| Item | Value |
|------|--------|
| Route prefix | `DiscoveryCuration` |
| HTTP trigger | `AuthorizationLevel.Anonymous` (Azure Functions) |
| **GET permission** | `curate` |
| **POST permission** | `curate` or `curate:supervised` |
| **POST submit-outcome permission** | `curate` |

Permissions are Auth0 API permissions (JWT `permissions` / OAuth `scope`, checked via `ClientPrincipal.HasScope`). Requests without them receive **401 Unauthorized**.

### Supervised curators

| Permission | Meaning |
|------------|---------|
| `curate` | Normal curator. POST applies the submit immediately. |
| `curate:supervised` | Discovery submits are **held for a supervisor** instead of applied (see [Supervised submit](#supervised-submit-curatesupervised); with `submitStaging` on they are [staged](#supervised-submit-with-staging-on) instead). Takes precedence over `curate` / `admin` on POST. |
| `supervise` | May review and apply held submissions (endpoints arrive in a follow-up PR; `admin` may also supervise). |

Setting up supervised curators, their supervisors and bots: [supervised-curators-and-bots.md](supervised-curators-and-bots.md).

**Supervised users must hold both `curate` and `curate:supervised`.** Only discovery submit is supervised: `curate` is still needed to GET discovery reports and is what lets them edit episodes/podcasts/subjects directly. `curate:supervised` alone can POST but cannot GET.

Optional supervisor mapping: Auth0 `app_metadata.supervisorIds` exposed by a Post-Login Action as the `https://api.cultpodcasts.com/supervisors` claim; when absent, any `supervise`/`admin` holder may supervise. Send the same Auth0 bearer token / Easy Auth headers used for other curation endpoints (`Episode`, `Podcast`, `Subject`, etc.).

Base URL is your deployed API host (production: `api-infra` function app). Exact host depends on environment; path is `/api/DiscoveryCuration` unless your hosting adds a prefix.

---

### MCP sign-in of a supervised curator (#2224)

A token for the MCP resource (`<api audience>/mcp`) holding `use:mcp`, `curate` **and** `curate:supervised` and neither `supervise` nor `admin`, is accepted on the routes below and no others. It must be a person's sign-in: a machine (client-credentials) token for the MCP resource is refused (#2242), and machine clients use the Api audience:

| Function | Why |
| --- | --- |
| `GET DiscoveryCuration` | the discovery room |
| `POST DiscoveryCuration` | supervised submit: held for a supervisor, or staged with `submitStaging` on |
| `GET DiscoverySubmissions` | the caller's own submissions |
| `GET DiscoverySubmissions/{submissionId}` | one of the caller's own submissions (403 for another's) |
| `GET episode/{podcast}/{episodeId}` | for proposals (cultpodcasts/Api#569), these fields only: `id`, `podcastId`, `podcastName`, `contentKind`, `title`, `description` (both as stored), `subjects`, `searchTerms`, `ignored`, `removed` |

A submit is never applied (held, or staged with `submitStaging` on) and only the caller's own submissions are shown. There is no review, apply or merge. One submit carries at most **50 reports** (`ids`); a larger request is refused with **400** `{ message }` and nothing is held (#2241). Api-audience callers (web and machine clients) are unchanged.

## Endpoints

### GET `DiscoveryCuration`

Returns all **unprocessed** discovery results, optionally including ML-auto-hidden items. Reports held for supervisor review (`PendingSupervisor`) are listed in `awaitingReview` and their results are **not** in `results`.

#### Query parameters

| Parameter | Type | Default | Description |
|-----------|------|---------|-------------|
| `includeHidden` | boolean | `false` | When `true`, includes results where `autoHidden === true`. When `false`, those rows are omitted from `results` but still counted in `hiddenCount`. |

Examples:

```
GET /api/DiscoveryCuration
GET /api/DiscoveryCuration?includeHidden=true
```

#### Response shape

```json
{
  "ids": ["<discovery-report-document-guid>", "..."],
  "results": [ /* DiscoveryResponseItem[] */ ],
  "hiddenCount": 42,
  "awaitingReview": [
    { "id": "<discovery-report-document-guid>", "discoveryBegan": "2026-10-11T06:00:00Z", "resultCount": 37 }
  ]
}
```

| Field | Description |
|-------|-------------|
| `ids` | GUIDs of **discovery report documents** (`DiscoveryResultsDocument`). Required for POST — pass these back as `ids` in the submit body. |
| `results` | Flat list of candidate episodes from all unprocessed reports (filtered/sorted — see below). |
| `awaitingReview` | Reports held by a supervised curator's submit, awaiting a supervisor (`[]` when none). Not curatable: do not put these ids in POST `ids`. |
| `hiddenCount` | Total count of results with `autoHidden: true` across all unprocessed reports, **regardless of** `includeHidden`. Use for a badge (“42 hidden”). |

#### Sort order

Results are sorted server-side:

1. **`acceptProbability` descending** (highest confidence first)
2. **`released` ascending** (older release date first as tie-breaker)

Items with no score (`acceptProbability: null`) sort last (treated as `-1` internally).

#### `DiscoveryResponseItem` fields

| Field | Type | Notes |
|-------|------|-------|
| `id` | GUID | Result ID — use in POST `resultIds` to accept |
| `reportId` | GUID | The report (one of `ids`) that holds this card; for a deduplicated card, the report of the copy that survived. Name only the reports you reviewed in POST `ids`: every card of a named report that is not accepted is rejected. |
| `episodeName` | string? | |
| `showName` | string? | |
| `episodeDescription` | string? | |
| `showDescription` | string? | |
| `released` | ISO 8601 datetime | UTC |
| `duration` | timespan string | e.g. `"01:23:45"` |
| `urls` | object | `apple`, `spotify`, `youTube` episode URLs |
| `youTubeChannelId` | string? | YouTube channel id, when the discovery run recorded it |
| `spotifyId` | string? | Spotify show id, when the discovery run recorded it |
| `appleId` | number? | Apple podcast id, when the discovery run recorded it |
| `subjects` | string[] | Matched subject tags |
| `youTubeViews` | number? | |
| `youTubeChannelMembers` | number? | |
| `imageUrl` | URI? | |
| `discoverService` | string[] | Source services: `ListenNotes`, `Spotify`, `YouTube`, `Taddy` |
| `enrichedTimeFromApple` | boolean | |
| `enrichedUrlFromSpotify` | boolean | |
| `matchingPodcasts` | array? | `{ id, name, visible, visibleEpisodes, kind? }` for known catalogue matches. `visible` is false when that podcast (or parent) is removed; the curation card shows the removed icon. `kind` is `NewsOrganisation` or `TvShow` when the channel / show belongs to a catalogue parent (then `visibleEpisodes` counts its not-removed reports / episodes); omitted for podcasts. A migrated podcast keeps its id, so `matchingPodcastIds` on stored results resolves to the parent |
| **`acceptProbability`** | number? | **0.0–1.0** ML estimate that a curator would accept this episode. `null` if not scored (legacy reports). |
| **`autoHidden`** | boolean | **`true`** when `acceptProbability < 0.05` (production threshold). Hidden from default GET. |

**Not exposed on GET:** per-result `state` (all items in an unprocessed report are effectively pending curation).

---

### POST `DiscoveryCuration/{resultId}/ban`

Curator command. Removes the show behind one open discovery result.

- If exactly one podcast has that YouTube channel, Spotify show, or Apple podcast id, it is marked `removed`.
- If several podcasts match and the card's `matchingPodcastIds` name exactly one of them, that podcast is marked `removed`. A playlist-scoped show and the channel-wide outlet on the same channel are different podcasts.
- If several podcasts match and the card does not name exactly one of them, the command is **409** and nothing is written.
- If none match, a minimal podcast is created from those ids and the show name, with `removed: true`.
- An open result is one in an `Unprocessed` report or in a report held for a supervisor (`PendingSupervisor`), so the command also works from the submission review page. Stamping a card never changes its report's state. After the 202 the review page GETs `DiscoverySubmissions/{id}` to see `visible: false`; the command does not change the submission's picks.
- Other open results are linked when their YouTube channel id, Spotify show id, or Apple podcast id matches. A result that only has an episode URL is resolved first. A shared show title does not link a card. The banned podcast id is added to `matchingPodcastIds` even when that array already has entries.

The response is **202 with an empty body**. It does not include the podcast. The client GETs `DiscoveryCuration` again (the result's `matchingPodcasts[].id`, `visible: false`) and then GETs `podcast/{id}`.

`curate` is required. A news organisation or TV show that already owns the channel is **409**. So is an ambiguous catalogue match. A missing YouTube or Spotify lookup is a warning and the ban continues with any ids already resolved. A missing result is **404**.

Future discovery runs drop an episode when the podcast that owns it, or a catalogue parent, is removed. A removed channel-wide outlet does not drop a video that is in a live playlist-scoped show on that channel. A video that is not in the playlist stays dropped, and Save rejects it.

---

### Discovery identity holds (`DiscoveryCuration/holds`)

A video on a YouTube channel shared by several playlist-scoped podcasts, none of whose playlists contain it, no longer fails the item. Save records a **hold** and the item's result message is `IdentityHoldOpen` (stamped `AcceptError` on the processed report, no error text). The curator chooses the podcast. Design, TTL and companions: [discovery-identity-holds.md](discovery-identity-holds.md).

| Route | Permission | Kind | Result |
|-------|------------|------|--------|
| `GET DiscoveryCuration/holds` | `curate` | query | `{ "count": 2, "holds": [ DiscoveryIdentityHoldDto ] }`, open holds oldest first. `count` is the Discovery tab badge. |
| `POST DiscoveryCuration/holds/{holdId}/resolve` body `{ "podcastId": "<guid>" }` | `curate` (403 if the caller also holds `curate:supervised`) | command | **202**, no body. Re-submits the held result with that podcast, then closes the hold. 400 not a candidate, 404 unknown hold, 409 closed the other way / different podcast already chosen / report not processed, 500 ingest failed (hold stays open). Repeating the same choice is 202. |
| `POST DiscoveryCuration/holds/{holdId}/dismiss` | `curate` | command | **202**, no body. Closes the hold without ingesting; 404 unknown, 409 already resolved. Repeating is 202. |

`holdId` is the discovery result id. `DiscoveryIdentityHoldDto`: `id`, `discoveryResultsDocumentId`, `createdUtc`, `videoId`, `videoUrl`, `title`, `thumbnailUrl`, `channelId`, `channelTitle`, `candidates[] { podcastId, name }`, `preselectedPodcastId` (omitted unless one candidate is obvious). After a 202 the client GETs `holds` again; a resolved hold has left the list. Submit URL still answers the same ambiguity with its 409 candidates.

---

### GET `DiscoveryCuration/{resultId}/film-candidates`

Query, `curate`: existing films ranked for one result in the queue (#2058), for the "Is this a film?" step of review. Query string: `q` (text, or a film, IMDb or TMDB id; blank uses the result's title) and `limit` (default 10, at most 200). Same body as the episode route `GET episode/{podcastId}/{episodeId}/film-candidates`, plus `carriesFilms`: true when the result is held by podcasts that all carry films and is not routed to a news organisation, news show or TV show. With nothing typed and `carriesFilms` false, no films are searched and `films` is empty. 404 when the result is not in the unprocessed queue.

To attach the result to a film the curator picks, submit it with `kindDecisions[resultId] = "select"` and `selectedKindKeys[resultId] = "catalogue:film:<filmId>"`.

**Keep as podcast on the episode (#2195).** The answer is held on the episode (`keepAsPodcast`), so it is not asked
again. `PUT episode/{podcastId}/{episodeId}/keep-as-podcast` sets it and `DELETE` clears it (`curate`, empty 202;
404 unknown episode; 409 the episode kept changing). The episode film-candidates response and the curator's episode
read report it. Accepting a discovery result with `kindDecisions[resultId] = "continue"` sets it on the podcast
episode the accept created or attached to. Merges carry it to the episode that survives. With `submitStaging` on there is
no episode yet, so the answer is saved on the staged item instead (see [curator choices](staged-submissions.md#curator-choices-2253)).

---

### POST `DiscoveryCuration/submit-outcome`

**CQRS query** (POST-with-body; no GET). Reads durable per-result stamps after Save so the UI can reconcile a lost HTTP response without re-ingesting. Does **not** change Cosmos state.

#### Auth

Requires JWT permission **`curate`** (same as GET). `curate:supervised` alone is not enough.

#### Request body

Same id shape as submit:

```json
{
  "ids": ["<discovery-report-document-guid>"],
  "resultIds": ["<result-guid>", "..."]
}
```

| Field | JSON name | Description |
|-------|-----------|-------------|
| Document IDs | `ids` | Discovery report document GUIDs from the submit that may have lost its response. |
| Result IDs | `resultIds` | Result GUIDs to look up (accepted, rejected, or errored). |

Both arrays are required and non-empty; otherwise **400** `{ "message": "ids and resultIds are required." }`.

#### When to call

After a Save (POST `DiscoveryCuration`) times out, disconnects, or returns an ambiguous failure — poll this endpoint with the same `ids` / `resultIds` until stamps settle (`Accepted` / `AcceptError` / `Rejected`) or you decide to retry errored items.

#### Response shape

```json
{
  "results": [
    {
      "discoveryItemId": "<guid>",
      "state": "Accepted",
      "podcastId": "<guid or null>",
      "episodeId": "<guid or null>",
      "message": null,
      "episodeName": "...",
      "showName": "..."
    }
  ]
}
```

Results are returned in the same order as `resultIds`.

| `state` (string enum `DiscoverySubmitOutcomeState`) | Meaning |
|---------|---------|
| `Accepted` | Ingest succeeded; `podcastId` / `episodeId` are stamped for navigation. |
| `AcceptError` | Ingest threw or stamped an error; `message` holds error text when present. |
| `Rejected` | Result was not in the accepted set when the report was processed. |
| `Pending` | Result id was found on a report in `ids`, but `State` is still unset (claim/ingest in flight or stamp not written yet). |
| `Unknown` | Result id was **not** found on any of the given documents (wrong id or wrong `ids`). |

JSON uses the enum **name** as a string (`JsonStringEnumConverter`). This is not the same type as Cosmos `DiscoveryResultState` (which has no `Pending`/`Unknown`).

`Pending` vs `Unknown`: use `Pending` to keep polling the same submit; use `Unknown` to fix the client request (id not in those reports).

---

### POST `DiscoveryCuration`

Accepts a subset of discovery results and closes the associated report(s).

#### Request body

```json
{
  "ids": ["<discovery-report-document-guid>"],
  "resultIds": ["<result-guid-to-accept>", "..."]
}
```

| Field | JSON name | Description |
|-------|-----------|-------------|
| Document IDs | `ids` | One or more discovery report document GUIDs (from GET `ids`). |
| Accepted result IDs | `resultIds` | Result GUIDs the curator **accepts**. All other results **in those documents** become rejected when the report is processed. A result whose podcast is removed is not ingested and is stamped rejected even if its id is in this list. |

**Important:** POST operates on **whole documents**. If a report contains 100 results and the curator accepts 3, send all report IDs in `ids` and only the 3 accepted GUIDs in `resultIds`. The remaining 97 (including auto-hidden items never shown in the default GET) are marked **`Rejected`**.

Hidden items can still be accepted: load them with `includeHidden=true`, include their IDs in `resultIds`.

#### Response shape

```json
{
  "message": "Success",
  "errorsOccurred": false,
  "results": [
    {
      "discoveryItemId": "<guid>",
      "podcastId": "<guid or null>",
      "episodeId": "<guid or null>",
      "message": "CreatedEpisode"
    }
  ],
  "searchIndexerState": "Success"
}
```

| Field | Description |
|-------|-------------|
| `errorsOccurred` | `true` if any submit threw; those items get `AcceptError` state |
| `results[].message` | `DiscoverySubmitResultState` name (e.g. `CreatedEpisode`, `EnrichedEpisode`, `EpisodeAlreadyExists`), `Error`, or `Staged` (with `submitStaging` on). With `submitStaging` on, an item whose plan is empty (an enrich, an already-exists) takes the Immediate branch and reports the same `DiscoverySubmitResultState` name (mapped by `ISubmitResultAdaptor`), never a raw `SubmitResultState` name such as `Created` or `Enriched`. A refused or held persisting submit (rejected URL, needs a curator, redirect-source name, service-link conflict hold, removed podcast) is `Error` with the reason in `error`, so the item is `AcceptError`, as in the flag-off ingest (#1821). A result from which nothing could be added (no link; links with different owners) is `Error` with a `Not added: ...` reason, never `NoUrls` / `DifferentPodcasts` (#2126) |
| `results[].contentKind` | `NewsReport` or `TvShowEpisode` when the result's channel / show belongs to a news organisation / TV show: it was stored under that parent (no podcast is created) and `episodeId` / `podcastId` are the item and the parent. Omitted for podcast episodes. Same field on submission `itemOutcomes[]` |
| `searchIndexerState` | Azure Search indexing outcome for created/updated podcast episodes (news reports / TV episodes are indexed at submit) |

Routing: each URL goes through the toolbar submit's channel-owner rule (`IEpisodeUrlRouter`, RPP #1054): the owning
podcast, unless a news organisation / TV show owns the channel / show (or the podcast is playlist-scoped and the video
is not in its playlist). If no parent's `indexing` holds the YouTube channel id, a single news organisation / TV show
named like the channel title (case-insensitive) that claims no YouTube channel and is not removed gets the URL, with a Warning asking the
curator to set its `youTubeChannelId`. URLs owned by different podcasts / parents give `DifferentPodcasts`; a removed owning parent
fails the item. For a parent, the first owned URL stores (or matches) the item; the other URLs it owns are submitted
enrich-only, so they can add links to that item but never create a second news report / TV episode. If no owned URL
produces an item, the item fails with an error naming the parent.

HTTP **500** on catastrophic failure with `{ "message": "Failure" }`.

HTTP **409** `{ "message": "...", "documentIds": [...] }` when any report cannot be claimed (held for supervisor review, already processed, or changed concurrently). Nothing is submitted.

HTTP **409** with the submit outcome (`{ "conflict": "KindTargetConflict", "message", "errorsOccurred": true, "results": [{ "discoveryItemId", "message": "KindTargetConflict", "error": "Film '<name>' already has a different spotify link (<url>). ..." }] }`) when a kind `select` names a film holding a different Spotify / Apple link (#1909). Nothing is claimed or written. Discriminate from the unavailable-reports 409 by `conflict`, which only the outcome 409 carries (#1920); clients should show each `results[].error`.

#### Claim before submit

The API first claims **every** report in `ids` by moving it `Unprocessed → Processed` with an ETag-guarded write, **before** any episode is submitted. All-or-nothing: if any claim fails, reports already claimed are released and the request returns 409. This makes a normal submit and a supervised hold mutually exclusive. Resubmitting an already-processed report returns 409 (it used to re-ingest).

#### Supervised submit (`curate:supervised`)

With `submitStaging` on, the submit goes [straight to staging](#supervised-submit-with-staging-on) instead. With it off,
the same request body is **held, not applied**:

1. Every report in `ids` must be `Unprocessed`, else **409** `{ message, documentIds }`.
2. Every id in `resultIds` must belong to those reports, else **400** `{ message, resultIds }` naming the unknown ids. Nothing is held.
3. Reports move `Unprocessed → PendingSupervisor` (ETag-guarded; rolled back on conflict).
4. A `DiscoverySubmission` (container `DiscoverySubmissions`) is saved as `Pending` with the submitter's `sub`, report ids and accepted ids exactly as sent. If the save fails, the submission is deleted and the reports released.
5. Response **202**:

```json
{ "submissionId": "<guid>", "status": "Pending" }
```

**Nothing is ingested**: no episode/podcast creation, no search indexing, no result states. Only a supervisor applying the submission moves held reports to `Processed` and ingests.

#### Supervised submit with staging on

With `submitStaging` on, a `curate:supervised` submit is not held and needs no apply (#2253). Each id in `resultIds`
becomes a [staged submission](staged-submissions.md#supervised-discovery-picks-2253) carrying the submitter's notes, or
changes nothing. Nothing is written to the catalogue.

- **200** with the outcome shape of a curator submit. `results[].message` is `Staged` or `AlreadyStaged` (both with
  `stagedSubmissionId`), `NeedsCurator` (reason in `error`; the card stays open with `needsCurator: true`) or `Error`.
- Cards not picked stay open. Staged cards leave `GET DiscoveryCuration`. A report closes when all its results are staged.
- An existing item's notes are not changed by a later submit (`AlreadyStaged`).
- A repeat of a submit answers `AlreadyStaged` with the same ids. `idempotencyKey` is validated but not stored. An
  expired or discarded item is gone: its card does not return.
- **400** for unknown result ids, invalid notes or suggestions, or notes on a result that was not picked (they are kept
  only on staged items). **409** when a report is not `Unprocessed`.
- Curator answers in the request (language, identity, kind, podcast) are ignored.

#### Subject suggestions (advisory, supervised submit only; #1995 / #1984)

A `curate:supervised` submit may also carry `subjectSuggestions`: subjects the agent thinks match a result (for example when the group is named only in the podcast, so the subject matcher found none).

```json
{ "ids": ["…"], "resultIds": ["…"],
  "subjectSuggestions": [{ "resultId": "<guid>", "subject": "Flat Earth", "reason": "The show is about it.", "matchedTerms": ["flat earth", "globe"] }] }
```

One validator (`DiscoverySubjectSuggestionRules`) runs before anything is held; any failure is **400** `{ message }` listing every problem, and nothing is held or saved:

| Rule | Cap |
|------|-----|
| `resultId` | must be a result in the submitted reports (accepted or not) |
| `subject` | required, non-blank, max **200** characters (trimmed) |
| `reason` | required, non-blank, max **1000** characters (trimmed) |
| `matchedTerms` | required array (`[]` allowed), max **20** terms, each non-blank and max **200** characters; stored trimmed and de-duplicated (case-insensitive) |
| count | max **15** per result, max **100** per submission |
| duplicates | the same subject (case-insensitive) twice for one result is refused |

Stored on the `DiscoverySubmission` as `subjectSuggestions[]` `{ id, resultId, subject, reason, matchedTerms }` (`id` is assigned by the server). Suggestions are **advisory only**: they are never applied to a result's `subjects` / `subjectMatches`, never reach the subject matcher and never change an episode. They are shown on the held submission and a supervisor can remove one (below). Ignored on a non-supervised submit.

---

#### Submitter notes (advisory, supervised submit only; #2215 / #2213)

A `curate:supervised` submit may also carry:

```json
{ "submissionNote": "...", "idempotencyKey": "...",
  "submitterItems": [{ "resultId": "<guid>", "confidence": "keep", "note": "...",
    "languageCode": "es", "languageNote": "...", "nonCanonicalSubjects": ["..."],
    "suggestedSearchTerms": ["..."], "flaggedWrongSubjects": [{ "subject": "...", "reason": "..." }] }] }
```

Limits: 200 items, one per result; `submissionNote` 2,000 characters; `note` 1,000; `languageNote` 300; `languageCode` 20; non-canonical subjects 10 of 120; search terms 20 of 100; flagged subjects 10 (subject 200, reason 200); `idempotencyKey` 100. A breach refuses the whole submit (400).

- A submit carrying any of these three without `curate:supervised` is refused (403) and nothing is applied.
- A repeat with the same `idempotencyKey` from the same submitter over the same set of reports answers 202 with the submission already made. A `Released` submission is never replayed, so the key may be used again for a new hold.
- The same key over a different set of reports, while its submission is not `Released`, is **409** `{ message, documentIds: [], submissionIds }` and holds nothing.
- A 409 for held reports also carries `submissionIds`: the caller's own submissions over them (never anyone else's).
- They are stored on the submission and returned by the detail read: `submissionNote`, and `submitter` on each result. They are separate from supervisor comments and are never applied to episodes or used to create subjects.
- Matching podcasts on a result carry `defaultSubject` and `language` when the podcast has them.

## Supervised discovery (held submissions and supervisor review)

Some curators (typically AI agents) carry the Auth0 permission **`curate:supervised`**. Their discovery
submits are **held**, not applied, until a supervisor reviews and applies them.

### Report and submission states

| Entity | States |
|--------|--------|
| Discovery report (`DiscoveryResultsDocument.state`) | `Unprocessed` → `PendingSupervisor` → `Processed` |
| Submission (`DiscoverySubmission.status`) | `Pending` → `Applied` \| `PartiallyApplied` \| `ApplyFailed`, or `Pending` → `Released` (no reject/return) |

Submission statuses:

| Status | Meaning | In supervisor queue |
|--------|---------|---------------------|
| `Pending` | Held, nothing ingested | yes |
| `ApplyFailed` | Apply failed. With no `itemOutcomes`: failed before any submit, reports back in `PendingSupervisor` (apply again or release). With `itemOutcomes`: every attempted item failed (retry/abandon) | yes |
| `PartiallyApplied` | Some items ingested, some `Failed`; reports are `Processed` | yes |
| `Applied` | Terminal; every item `Succeeded` or `Abandoned` | no |
| `Released` | Terminal; supervisor released the held reports to `Unprocessed`, nothing ingested | no |

- Only `Processed` reports are ingested as episodes.
- **Only a supervisor apply can promote a `PendingSupervisor` report to `Processed`.** A `curate:supervised`
  caller can never reach `Processed` by any route, even if their token also has `supervise` or `admin`.
- `POST DiscoveryCuration` by a `curate:supervised` caller returns **202** `{ "submissionId", "status": "Pending" }`,
  moves the reports to `PendingSupervisor` and ingests nothing. Held reports are listed under `awaitingReview` on
  `GET DiscoveryCuration`; anyone else submitting a held report gets **409**.

### Permissions

| Permission | May |
|-----------|-----|
| `supervise` | List the review queue, read, save a review, apply |
| `admin` | Same as `supervise`, and overrides supervisor mapping |
| `curate:supervised` | List **own** submissions and read them (status, comments, diff). Never review/apply |

Optional supervisor mapping: the supervised curator's token may carry the custom claim
`https://api.cultpodcasts.com/supervisors` (array of supervisor `sub` values, from Auth0 `app_metadata`).
It is captured on the submission at submit time (`supervisorSubjects`). When present, only those supervisors
(or an admin) may review/apply it; when absent, any supervisor may. Nobody but an admin may review their own submission.

Unknown permission → **401** (controller gate). Permitted but not allowed for this submission → **403**.

### POST `DiscoverySubmissions/convert-to-staged`

Command, `admin`, only with `submitStaging` on (404 otherwise). Run it once after the flag is turned on, to turn what
was already held into staged items (#2253). It answers **202** `{ queued, notQueued, needsAttention }` and queues each
held submission (`Pending`, or `ApplyFailed` with nothing ingested) on the apply queue. For each one:

- the accepted set (the supervisor's saved final set when there is one) is [staged](#supervised-submit-with-staging-on)
  under the submitter, with their notes and recorded supervisors;
- the other cards are open again, and the submission becomes `Released` with the reason `Converted to staged items.`;
- if a pick cannot be staged, nothing is released: the submission returns to its earlier status with `applyError`, and
  the command can be run again (a link already staged is not staged twice).

`needsAttention` counts submissions part-way through an apply (`PartiallyApplied`, `Applying`, or `ApplyFailed` with
item outcomes); finish or retry those first. Supervisor comments stay on the retired submission.

### GET `DiscoverySubmissions`

Query. Supervisor/admin: reviewable queue (`Pending` + `ApplyFailed` + `PartiallyApplied` the caller may review), oldest first.
Supervised curator: their own submissions (any status), newest first.

```json
{
  "view": "supervisor",            // or "submitter"
  "pendingCount": 2,               // badge count (supervisor: queue length incl. failures; submitter: own Pending)
  "submissions": [{
    "id": "guid", "status": "Pending", "submitterSubject": "auth0|…", "submittedAt": "…Z",
    "discoveryResultsDocumentIds": ["guid"], "submitterAcceptedCount": 3,
    "supervisorSubject": null, "appliedAt": null, "reportComment": null,
    "itemCommentCount": 0, "applyError": null,
    "failedCount": null, "succeededCount": null, "abandonedCount": null,   // null until an apply ingested
    "releasedAt": null, "releaseReason": null
  }]
}
```

### GET `DiscoverySubmissions/{submissionId}`

Query. Submitter or an allowed supervisor; otherwise 403; unknown id 404.

```json
{
  "id": "guid", "status": "Pending", "etag": "\"…\"", "canReview": true,
  "submitterSubject": "auth0|…", "submittedAt": "…Z",
  "submitterAcceptedResultIds": ["guid"],
  "supervisorAcceptedResultIds": null, "addedBySupervisorResultIds": null, "removedBySupervisorResultIds": null,
  "reportComment": null,
  "itemComments": [{ "resultId": "guid", "comment": "…" }],
  "supervisorSubject": null, "appliedAt": null, "applyError": null, "erroredResultIds": null,
  "itemOutcomes": [{                // null until an apply attempted ingestion
    "resultId": "guid", "state": "Failed",          // Succeeded | Failed | Abandoned
    "episodeId": null, "podcastId": null,
    "message": "Error",                              // ingester outcome (e.g. Created, Enriched, Error)
    "error": "HttpRequestException: …",              // why it failed; null unless last attempt failed
    "attempts": 1, "lastAttemptAt": "…Z"
  }],
  "releasedAt": null, "releaseReason": null,
  "reports": [{
    "id": "guid", "discoveryBegan": "…Z", "state": "PendingSupervisor",
    "results": [ /* every result, same item shape as GET DiscoveryCuration (incl. autoHidden) */ ]
  }],
  "history": [{ "at": "…Z", "actorSubject": "auth0|…", "action": "Submitted" }]
}
```

History actions: `Submitted`, `ReviewSaved`, `ApplyStarted`, `Applied`, `PartiallyApplied`, `ApplyFailed`, `ApplyConflict`, `RetryStarted`, `ItemsAbandoned`, `ReleaseStarted`, `Released`, `SubjectSuggestionRemoved`, `StateChanged` (admin override; also carries `fromStatus`, `toStatus`, `reason`; those fields are `null`/absent on other entries).

Each result in `reports[].results[]` carries `subjectSuggestions` `[{ "id", "subject", "reason", "matchedTerms": [] }]` when the submitting agent suggested subjects for it (omitted otherwise). It sits beside, never inside, `subjects` / `subjectMatches`.

### DELETE `DiscoverySubmissions/{submissionId}/subject-suggestions/{suggestionId}`

Command (`supervise`/`admin`, same gate as review/apply; `curate` and `curate:supervised` are 401). Removes one advisory subject suggestion (`id` from the detail GET). Body: none.

| Status | When |
|--------|------|
| **202** (empty body) | Removed, or already absent (idempotent). Re-GET the submission to rebind. |
| 404 | Unknown submission |
| 403 | Caller may not review this submission (supervisor mapping, own submission) |
| 409 | Submission is no longer reviewable (applied, applying, released, ...) |

No etag is needed: the removal re-reads and retries on a concurrent write. It changes nothing but `subjectSuggestions` (and appends a `SubjectSuggestionRemoved` history entry).

### PUT `DiscoverySubmissions/{submissionId}/review`

Command (`supervise`/`admin`). Saves a draft review; nothing is ingested. Omitted (`null`) fields are unchanged.

```json
{
  "etag": "\"…\"",                                 // required, from GET
  "reportComment": "…",                            // "" clears
  "itemComments": [{ "resultId": "guid", "comment": "…" }],  // replaces all; [] clears
  "acceptedResultIds": ["guid"]                    // final set: any results within the held reports
}
```

**202** command outcome (`DiscoverySubmissionCommandResponse`):

```json
{ "submissionId": "guid", "status": "Pending", "etag": "\"…\"",
  "addedBySupervisorResultIds": ["guid"], "removedBySupervisorResultIds": ["guid"],
  "message": null, "ids": null, "outcome": null, "itemOutcomes": null }
```

Errors: **400** ids outside the held reports (`message`) or comment over 4000 chars; **409** stale `etag` or the
submission is `Applied`; **403**/**404** as above.

### POST `DiscoverySubmissions/{submissionId}/apply`

Command (`supervise`/`admin`). Body `{ "etag": "…", "acceptedResultIds": ["guid"] | null }`. When
`acceptedResultIds` is omitted, the saved review set is used, else the submitter's set.

1. Verifies every report is still `PendingSupervisor` and the ids are within those reports (else 409/400).
2. Claims the submission (ETag-guarded; a concurrent apply gets 409 and ingests nothing), records final set + diff.
3. **Before any ingestion**, moves every report `PendingSupervisor` → `Processed` with a guarded (ETag) write,
   all-or-nothing. If any report cannot be claimed: **409**, nothing ingested, submission stays `Pending`
   (history `ApplyConflict`).
4. Replays the normal discovery ingest with the final set, stamps result states (`Accepted`/`Rejected`/`AcceptError`),
   re-indexes search.
5. Records per-item outcomes (`itemOutcomes`) and derives the status: `Applied` (all succeeded),
   `PartiallyApplied` (some failed) or `ApplyFailed` (all failed). Items the run never reached (aborted
   part-way) are `Failed` with a reason. Also records `supervisorSubject`, `appliedAt`.

**200** command outcome (`status` `Applied` or `PartiallyApplied`), same shape as review plus `outcome` (this run,
same shape as the `POST DiscoveryCuration` response, each item now with a nullable `error` reason) and
`itemOutcomes` (cumulative). Re-applying an `Applied` submission is a no-op **200** (`message: "Already applied."`).
Apply on `PartiallyApplied`, or `ApplyFailed` with outcomes, is **409** (use retry; never re-ingests).

**500** with `status: "ApplyFailed"`: either every item failed (see `itemOutcomes`, use retry), or the run failed before
any episode submit, in which case `itemOutcomes` is null and the reports were returned to `PendingSupervisor`
(apply again or release). Once an episode submit was attempted reports stay `Processed` (no double ingestion).

**200** decision hold (`status` `LanguageDecisionRequired`, `KindDecisionRequired` or `IdentityDecisionRequired`):
the preflight needs a supervisor answer before anything is claimed or ingested. The submission is restored to its
previous status, but the claim and restore both write it, so the response carries the **new `etag`**. Re-POST apply
with that `etag` plus the decision maps (`languageDecisions`, `kindDecisions` `select|continue|cancel` keyed by
result id, `selectedKindKeys`, `identityDecisions`, `selectedIdentityKeys`); the page's original etag is stale and
gets **409**. **400** `InvalidKindDecision` and the report-claim **409** also return the new `etag`. If the restore
cannot be recorded the response is **500** `ApplyFailed` with the "Outcome could not be recorded" message (#1456).

**Kind suggestions on a mapped show (#1873).** `kindHolds` normally come only from unmapped results. A result whose
Spotify / Apple / YouTube owner is already mapped to a catalogue parent (news organisation, news show, TV show) keeps
its routing but still gets an **existing film** candidate (`catalogue:film:<filmId>`, applied through the existing
kind `select` and `AttachToFilm`) when all of these hold: the folded result title (a trailing `(YYYY)` stripped)
**equals** the film's name or an alternative title (no word-bounded or fuzzy run, so "Faith" never offers "Fe", #1497);
the runtime is inside the catalogue duration band when both sides have one; a year written after the title equals the
film's release year; and the result's release date is not before the film's release year. No TMDB, TV show or news
report candidates are offered for a mapped result. The candidate carries the film's release year in the existing `year`
field (no contract change). It is only a candidate: never pre-selected, the default stays the ordinary episode, nothing
is auto-attached, and the podcast-level flag is the separate #1872 section below. **Scope:** "mapped" means owned by a news organisation, news show or TV show (`ICatalogueParentLookup.FindByOwner`).
A **podcast-owned** show is not a parent there, so it takes the ordinary unmapped rule (word-bounded title run of at
least eight characters, plus TV, news and TMDB candidates). So #1873's podcast-owned scenario (Spotify "Our Father,
The Manic Cult Leader" vs film "Manic") is **not** solved by #1873 (see the next section, #1872). The mapped path reads only the films collection. **False-positive caveat:** a review, commentary
or reaction episode that shares a film's exact title, has a film-length runtime and writes no year is still offered;
the curator picks `continue` to decline.

A TV show or news report name that only sits inside the other title needs two words there (a leading article does not
count), so a one-word name such as "Explained" is offered only when it is the item title or its show name (#2204).

**Podcast-owned shows that carry films (#1872).** #1873 / PR #1907 covered **only** results owned by a news
organisation, news show or TV show. It did **not** cover a podcast-owned show such as Real Stories, so a film like
"Manic" still became an ordinary episode. #1872 adds the missing half: the podcast PATCH takes `carriesFilms`
(`true` sets, `false` clears it back to null/off, omitted leaves it unchanged; default off; the PATCH is
acknowledged and the client GETs the podcast, whose read model reports `carriesFilms` only while it is true).
For a discovery result held by live podcast(s) that are **all** flagged `carriesFilms` (holders are the union across
the result's Spotify show, Apple show and YouTube channel, main or additional; a removed podcast is not an owner),
the kind suggester treats it like a mapped show (#1873): the strict rule (exact folded title, duration band, year checks; films only,
no TMDB / TV / news candidates), so the film is offered as `catalogue:film:<filmId>`. It is still only a candidate:
never pre-selected, the curator selects it with `kindDecisions` / `selectedKindKeys`, and nothing is auto-attached.
A flagged podcast with no matching film (exact, or the word match below) offers nothing. Nothing changes for other results: a result held by an
unflagged podcast (or by removed podcasts only, or by a flagged and an unflagged live podcast together) gets exactly
the suggestions it got before #1872 (the looser word-bounded film hint, TV, news and TMDB candidates). The #1909
Spotify/Apple 409 still applies to the select. The flag is a curator action (Real Stories is flagged in the UI after
deploy, not by a data change).

**A film title inside a longer title, and "Keep as podcast" (#1938).** For the same flagged-podcast results only, a
film whose title (or alternative title) appears as whole words inside a longer result title is offered too, after any
exact match and under the same duration and year rules. The title needs at least two words with a letter in them,
not counting a leading article: a one-word title ("Manic", "Faith", "The Cult") is only ever offered on an exact
match. An apostrophe or hyphen inside a word keeps it one word, so "Holy Hell's" does not match "Holy Hell". A
multi-word title that is also the name of a group can still be offered; the curator declines it once.

A `continue` answer on a film offer is stored on each live podcast holding the result (`declinedFilmIds`), once no
other item holds the submit. Those films are then not offered to that podcast again, on an exact title either;
attaching by hand stays possible. The podcast read model reports `declinedFilmIds`, and the podcast PATCH replaces
the list (an empty list clears it, omitted leaves it unchanged). `Podcast` keeps no unknown fields, so **every host
and tool that saves podcasts must run a build with this field**, or a save drops the list.

**Attaching to an existing film with a different link (#1909).** A kind `select` of `catalogue:film:<filmId>` attaches
the result's Spotify / Apple link to that film. A film holds one link per service, so when the film already holds a
**different** Spotify or Apple link (same service, another url; the same link, or a service the film lacks, still
attaches) the select is refused exactly like Move to film (#1522): **409**, nothing claimed, created, removed or
written, and the item's `error` carries the conflicting link (`Film '<name>' already has a different spotify link
(<url>). A film holds one link for this service.`). The check runs in the preflight (the language probe), so it covers
`POST DiscoveryCuration` (409 body is the submit outcome with `results[].error`), supervisor apply and retry
(`DiscoverySubmissions/{id}/apply|retry`, 409 command body with `outcome`; the submission is restored to its previous
status, history `KindTargetConflict`, and the response carries the new `etag`). The curator picks another film,
`continue` (ordinary episode) or `cancel`. A conflict found only at ingest (the film changed after the preflight, or a
retry) fails that item with the same message and writes nothing. YouTube keeps its own rule (a different upload is an
alternate). There is no new DTO: the conflicting link travels in the existing `error` string. But `POST DiscoveryCuration` now has
**two 409 bodies** (see the route's 409 list): `{ message, documentIds }` (reports not claimable) and the submit outcome
(`results[].error`, from this conflict). The outcome carries `"conflict": "KindTargetConflict"` (#1920; omitted on every
other outcome, and never present on the reports 409). Apply and retry carry it as `outcome.conflict`. The Worker
forwards both bodies unchanged and the website shows the item `error` text.
'Different' compares Spotify by episode id and Apple by its `i=` episode id (so a storefront, title slug, `?si=` or
`/intl-xx/` spelling never conflicts), falling back to the whole url when an id cannot be read; Move to film shares this
comparison (`ServiceLinkMerge.SameLink`).

> Note: an ingester result that is not an exception (e.g. `NoUrls`, `DifferentPodcasts`) counts as `Succeeded`
> with that `message`, matching the existing `Accepted` result state; only exceptions are `Failed`.

### POST `DiscoverySubmissions/{submissionId}/retry`

Command (`supervise`/`admin`). For `PartiallyApplied`, or `ApplyFailed` with `itemOutcomes`. Gated by submission
state, not report state (reports are `Processed`). Body:

```json
{ "etag": "\"…\"", "abandonResultIds": ["guid"] }   // optional: failed items to drop instead of retrying
```

Resubmits **only** items still `Failed` (never `Succeeded` or `Abandoned`), restamps only those results on their
reports, updates `itemOutcomes` (attempts, error), and re-derives status (`Applied` when nothing is `Failed`).
Abandoning all failed items closes the submission as `Applied` without ingesting. **200** command outcome as apply.
Errors: **400** abandoning an id that is not `Failed` (`ids`); **409** stale etag or nothing to retry; **403**/**404**.

### POST `DiscoverySubmissions/{submissionId}/release`

Command (`supervise`/`admin`; never `curate:supervised`). Releases the lock on a submission that has ingested
nothing (`Pending`, or `ApplyFailed` without `itemOutcomes`). Body `{ "etag": "…", "reason": "…" | null }`.
Moves each held report `PendingSupervisor` → `Unprocessed` (guarded), sets `status: "Released"`, `releasedAt`,
`releaseReason`, history `ReleaseStarted`/`Released`. Ingests nothing. **200** command outcome; `ids` lists reports
that were not held (left unchanged). **409** stale etag or submission already ingested/terminal.

### POST `DiscoveryReports/{documentId}/release` (admin)

Admin only (`admin`; not `supervise`, never `curate:supervised`). Returns a report stuck in `PendingSupervisor`
with no live submission (no `Pending`/unapplied `ApplyFailed` submission listing it) to `Unprocessed` (guarded).
Body `{ "reason": "…" | null }` (logged). **200** `{ "documentId", "status": "Released", "message" }`;
**409** if not `PendingSupervisor` or still held by a live submission (`submissionIds` lists them); **404** unknown.

### AI-teaching data

Each submission persists `submitterAcceptedResultIds`, `supervisorAcceptedResultIds`,
`addedBySupervisorResultIds` (the AI missed) and `removedBySupervisorResultIds` (the AI wrongly accepted),
plus report and item comments. No notifications are sent; UIs use `pendingCount` for a badge.

---

## ML scorer semantics

| Concept | Behaviour |
|---------|-----------|
| **Model** | LightGBM + MiniLM embeddings; trained on historical accept/reject labels |
| **`acceptProbability`** | Estimated P(curator accepts). Higher = more likely worth reviewing first |
| **`autoHidden`** | Set at ingest when `acceptProbability < 0.05` (config: `discover__scorer__AutoHideThreshold`) |
| **Persistence** | Both fields stored on each `DiscoveryResult` in Cosmos |
| **Default GET** | Omits `autoHidden: true` rows from `results` |
| **Curator authority** | Scorer never writes `Accepted`/`Rejected`; only POST does |

Retraining and shipping a new model blob: [discovery-classifier-unpark-runbook.md](discovery-classifier-unpark-runbook.md).

Public **discovery-info** counts (site badge / notification) use **visible** results only (`!autoHidden`).

---

## State after POST

### Document level (`DiscoveryResultsDocument`)

| Before | After POST (`curate`) | After POST (`curate:supervised`) |
|--------|------------|------------|
| `Unprocessed` | `Processed` | `PendingSupervisor` |
| `PendingSupervisor` | 409, unchanged | 409, unchanged |

`PendingSupervisor → Processed` happens only when a supervisor applies the held submission. `SetProcessed` (Discover CLI) and result stamping never promote held reports.

### Result level (`DiscoveryResult`)

| Condition | State |
|-----------|--------|
| ID in POST `resultIds`, submit succeeded | `Accepted` |
| ID in POST `resultIds`, submit threw | `AcceptError` |
| All other results in the document | `Rejected` |

Enum values: `Unprocessed`, `Rejected`, `Accepted`, `AcceptError`.

---

## Legacy / unscored reports

Discovery reports created **before** the scorer deployed (or before backfill) have:

- `acceptProbability`: **`null`**
- `autoHidden`: **`false`**

They appear in the default GET like before, unsorted by score (sorted last due to null probability). `hiddenCount` is **0** for those reports.

No backfill is required for the UI to function; scorer fields simply absent until new discovery runs or a future backfill job.

---

## Example responses

### GET default (`includeHidden=false`)

```json
{
  "ids": ["a1b2c3d4-e5f6-7890-abcd-ef1234567890"],
  "hiddenCount": 2,
  "results": [
    {
      "id": "11111111-1111-1111-1111-111111111111",
      "showName": "True Crime Weekly",
      "episodeName": "Inside the Compound",
      "released": "2026-06-12T08:00:00Z",
      "acceptProbability": 0.82,
      "autoHidden": false,
      "matchingPodcasts": [
        { "name": "Similar Show", "visible": true, "visibleEpisodes": 12 }
      ],
      "subjects": ["Cult", "True Crime"],
      "discoverService": ["ListenNotes", "Spotify"]
    },
    {
      "id": "22222222-2222-2222-2222-222222222222",
      "showName": "Gaming Podcast",
      "episodeName": "Cult of the Lamb speedrun",
      "released": "2026-06-12T09:30:00Z",
      "acceptProbability": 0.06,
      "autoHidden": false,
      "matchingPodcasts": null,
      "subjects": [],
      "discoverService": ["YouTube"]
    }
  ]
}
```

Two results are auto-hidden server-side; they are not in `results` but `hiddenCount: 2` tells the UI they exist.

### GET with hidden (`includeHidden=true`)

Same as above, plus hidden rows:

```json
{
  "ids": ["a1b2c3d4-e5f6-7890-abcd-ef1234567890"],
  "hiddenCount": 2,
  "results": [
    { "id": "11111111-...", "acceptProbability": 0.82, "autoHidden": false },
    { "id": "22222222-...", "acceptProbability": 0.06, "autoHidden": false },
    { "id": "33333333-...", "acceptProbability": 0.02, "autoHidden": true },
    { "id": "44444444-...", "acceptProbability": 0.01, "autoHidden": true }
  ]
}
```

### POST accept two items

```json
POST /api/DiscoveryCuration
{
  "ids": ["a1b2c3d4-e5f6-7890-abcd-ef1234567890"],
  "resultIds": [
    "11111111-1111-1111-1111-111111111111",
    "22222222-2222-2222-2222-222222222222"
  ]
}
```

All other results in that document (including hidden) → `Rejected`.

---

## UI use cases

### 1. Ranked review queue (default)

Use default GET. Results arrive **highest `acceptProbability` first**. Curator works top-down; low-confidence noise is already removed from view.

### 2. “Hidden” tab or toggle

- Show badge: **`hiddenCount`** from default GET (“Review 42 hidden”).
- Toggle or second tab: refetch with **`?includeHidden=true`**.
- Style hidden rows (muted, separate section). Allow individual accept from hidden list.

### 3. Score badges

Display `acceptProbability` as percentage or tier:

| Probability | Suggested UI |
|-------------|--------------|
| ≥ 0.50 | Green / “Likely match” |
| 0.05 – 0.50 | Neutral / “Review” |
| < 0.05 | Hidden by default; if shown, red / “Unlikely” |
| `null` | Gray / “Unscored” (legacy) |

### 4. Bulk accept high-confidence

Client-side filter `acceptProbability >= 0.5` (or user-adjustable threshold), select all, POST those `resultIds`. Remaining visible + all hidden → rejected on submit.

**Caution:** confirm with user before bulk reject of unreviewed hidden items, or review hidden tab first.

### 5. Matching podcast highlight

`matchingPodcasts` with `visible: true` and `visibleEpisodes > 0` indicates strong catalogue signal — prioritize in UI even if probability is moderate.

### 6. Empty queue vs hidden-only

If `results.length === 0` but `hiddenCount > 0`, show “All pending items are auto-hidden” with CTA to open hidden review — not “nothing to curate”.

### 7. Submit UX

- Always POST the **`ids`** array from the last GET (all unprocessed report documents being closed).
- **`resultIds`** = checked rows only (from visible and/or hidden lists).
- Warn if closing reports with unchecked visible items (they will be rejected).
- Surface `errorsOccurred` and per-item `message` / `AcceptError` for retry flows.

### 8. Legacy reports

No score columns → fall back to release-date sort (API still applies nulls-last). No hidden tab needed (`hiddenCount: 0`).

---

## Related backend docs

- [interim-deployment.md](interim-deployment.md) — local Function deploy fallback when Actions is unavailable
- [discovery-backfill.md](discovery-backfill.md) — local `Discover.exe` CLI (not this API)
- [elimination-terms.md](elimination-terms.md) — admin list/add/remove routes for the index-time elimination terms (#1975)

## Source files (for agents patching the API)

| File | Role |
|------|------|
| `Cloud/Api/Controllers/DiscoveryCurationController.cs` | Routes, `curate` / `curate:supervised` auth |
| `Cloud/Api/Handlers/Discovery/PostDiscoveryCurationHandler.cs` | Supervised hold vs apply routing |
| `Cloud/Api/Services/Discovery/DiscoverySubmissionHoldService.cs` | Supervised hold |
| `Cloud/Api/Services/Discovery/DiscoveryCurationSubmitService.cs` | Claim, submit, stamp |
| `Cloud/Api/Handlers/DiscoveryCurationHandler.cs` | GET query param, POST orchestration |
| `Cloud/Api/Services/DiscoveryResultsService.cs` | Filter, sort, mark processed |
| `Cloud/Api/Dtos/DiscoveryResponse*.cs` | Response DTOs |
| `Class-Libraries/RedditPodcastPoster.Models/DiscoveryResult.cs` | Persisted fields including scorer |
| `Cloud/Api/Controllers/DiscoverySubmissionsController.cs` | Supervised-submission routes and permission gates |
| `Cloud/Api/Services/Discovery/DiscoverySubmissionReviewService.cs` | List/get/review/apply/retry/release |
| `Cloud/Api/Services/Discovery/DiscoverySubmissionRules.cs` | Who may review; supervisor diff |
| `Class-Libraries/RedditPodcastPoster.Models/Discovery/DiscoverySubmission.cs` | Persisted submission |


### In-progress state (`Applying`) and manual state override

Apply, retry and release first persist `status: "Applying"` in their ETag-guarded claim, with
`inProgressOperation` (`Apply` | `Retry` | `Release`) and `inProgressSince` (both returned in list/detail, `null` otherwise).
While `Applying`, review, apply, retry, release and stuck-report release all return **409**; the submission is shown
in the supervisor queue.

The final write is merged and retried (up to 3 attempts) if it gets a 412 while the submission is still held by the
same operation; if the outcome still cannot be recorded the command returns **500** with
`"Outcome could not be recorded…"` (never `200`).

An `Applying` submission is never changed automatically. If an operation dies mid-way, an admin inspects the
reports/catalogue and sets the status by hand:

`POST /DiscoverySubmissions/{id}/state` — **admin only** (`admin` permission).

Body:
```json
{ "status": "Pending", "etag": "\"…\"", "reason": "Apply crashed during claim; reports checked" }
```
- `status` (required): a `DiscoverySubmissionStatus` name, case-insensitive — `Pending`, `Applied`, `ApplyFailed`,
  `PartiallyApplied`, `Released`. `None`, `Applying` (would be stuck with no running operation), numbers and unknown
  names → **400**.
- `etag` (required): the submission's current ETag. Missing or stale → **409**.
- `reason` (optional, ≤ 4000 chars, longer → **400**).

Effect: sets `status`, clears `inProgressOperation`, `inProgressSince` (and the internal in-progress fields), and appends
a history entry `{ "action": "StateChanged", "actorSubject": "<admin>", "fromStatus": "Applying", "toStatus": "Pending",
"reason": "…" }`. Report states and item outcomes are **not** changed — fix those separately (e.g.
`POST /DiscoveryReports/{documentId}/release`) if needed.

Responses: **200** standard command response (new `etag`, `submissionStatus`, `diff`, `itemOutcomes`); **400** invalid
status (incl. `None`/`Applying`)/reason; **403** not admin; **404** unknown submission; **409** stale/missing ETag.

### Error bodies (camelCase DTOs)

- `POST /DiscoveryCuration` 409: `{ "message": "One or more reports are not available for curation.", "documentIds": ["<guid>"] }`
- Supervised `POST /DiscoveryCuration` 400: `{ "message": "Result ids are not in the submitted reports.", "resultIds": ["<guid>"] }`
- Missing subject (400), forbidden (403), not found (404), failure (500): `{ "message": "..." }`
- `DiscoverySubmissions/*` command errors (409/400/500) use the standard command response body.

## Push notification for a new AI discovery review (#1777)

When a supervised submit (`curate:supervised`, the AI review) saves a `Pending` `DiscoverySubmission`, the Api
sends **one** web push per submission to the existing `PushSubscriptions` (admins only today: `POST pushsubscription`
is admin-only; no per-recipient filtering). Title `New AI discovery review`, body `N picked from M report(s) awaiting
review.`, tag `discovery-review`, link `/discovery-review`.

- Trigger: `DiscoverySubmissionHoldService`, after both `Save(submission)` and `UpdateDiscoveryInfoContent()` succeed. A refused, conflicting, retried (409) or
  failed hold sends nothing. The push is best effort: a failure is logged as a Warning
  (`Discovery review push failed ...`) and never fails the 202, deletes the submission or releases the reports. A crash
  between save and send loses that one push (the queue badge still shows the review).
- Options section `discoveryReviewNotifications` (`DiscoveryReviewNotificationsOptions`, in `RedditPodcastPoster.PushSubscriptions` so the Api and Discovery hosts share it; registered by `AddDiscoveryReviewNotifications()`): `Enabled` (new-review push only), default `false`, and `PushTimeout`, default 5 seconds (the submit waits no longer than this for the push, then
  returns the 202 and logs `Discovery review push failed: timed out ...`; an abandoned send's late fault is logged too).
  Nothing is `required`, so no host fails at startup. The code default stays off, but Bicep
  sets `discoveryReviewNotifications__Enabled: 'true'` (`functions.bicep`), so the push is ON in production from #1783
  once the Actions provision applies it. `Enabled` is read only by the Api host (the new-review push); the overdue sweep in the
  Discovery host has its own switch, `OverdueEnabled` (below). To turn the push off, set the app setting to
  `false` or remove it via Bicep. Verification is tracked on #1780.
- The Api host registers `AddPushSubscriptions()` (publisher + options); the VAPID keys are already in `coreSettings`.
- Follow-up (not in this slice): non-admin supervisor audience (slice 3).

## Push notification for an overdue discovery review (#1782)

A report that is still `Unprocessed` (no AI submission has held it) 10 minutes after it was saved is **overdue**. The
Discovery host sweeps every 5 minutes (`DiscoveryReviewOverdueTrigger`, function `DiscoveryReviewOverdue`, NCRONTAB
`0 */5 * * * *`, next to `DiscoveryTrigger` in `Cloud/Discovery/Triggers`; no `RunOnStartup`) and sends **one batched push** per
run to the existing `PushSubscriptions` (admins only today). Title `Discovery review overdue`, body `N discovery
report(s) waiting over 10 minutes with no AI review.`, tag `discovery-review-overdue`, link **`/discovery`** (where an
Unprocessed report is curated).

- Age is the Cosmos `_ts` (save time). The projection query `SELECT VALUE c.id ... state = 'Unprocessed' AND NOT
  IS_DEFINED(c.overdueAlertedAt) AND c._ts` between `now - MaxAge` and `now - OverdueAfter` never reads the result arrays.
  Reports older than `MaxAge` (12 h) are ignored so enabling does not flood with backlog.
- One alert per stuck report: each report is **claimed before the push** by an ETag-guarded write of the single new model
  field `overdueAlertedAt` (UTC). Only the winner of a race counts it. At-most-once: a crash or failed push loses that alert and
  it is never repeated. The push is bounded by `PushTimeout` (an abandoned send's late fault is logged) and its own
  try/catch, so a push failure never breaks the sweep.
- Releasing a held report back to `Unprocessed` (`TryTransitionState` to `Unprocessed`) clears the marker; the write also
  moves `_ts`, so the 10 minutes restart.
- Silent when `DiscoveryScheduleConfig.enabled=false`.
- Own switch: `discoveryReviewNotifications:OverdueEnabled` (code default `false`; bicep `'true'`, so the sweep is ON in production once provisioned, #1777). `Enabled` (the new-review
  push) never turns the sweep on. Also `OverdueAfter` (default `00:10:00`) and `MaxAge` (default `12:00:00`); nothing is
  required, so no host fails at startup. Azure disable switch: `AzureWebJobs.DiscoveryReviewOverdue.Disabled` (set by
  `disableScheduledFunctions` in `functions.bicep`).
- Log prefixes (App Insights keys off them): Information: `Discovery review overdue sweep alerted ...`, `... skipped ...`, `... found no overdue reports ...`; Warning: `... failed ...`, `... failed to claim report ...`, `... push failed ...`.
- Cost: 288 executions/day, each one cross-partition projection query; RU not yet measured. Do not go below 5 minutes without re-checking.

## Toolbar badge data (published to R2, #2261)

Storage: R2 bucket `content` (the one holding `discovery-info`; the api Worker already binds it as `Content`), two objects, `application/json`. Each is a full snapshot rewritten from Cosmos, so the latest object is the whole state.

| Key | Holds | Published after |
|-----|-------|-----------------|
| `discovery-submission-badges` | the open supervisor queue | every submission write: held, review saved, state changed, apply or retry finished or failed, released, discarded |
| `discovery-hold-badges` | open identity holds | every hold write: added or refreshed, resolved, dismissed |

Keys can be overridden with `content:DiscoverySubmissionBadgesKey` and `content:DiscoveryHoldBadgesKey`; production uses the defaults.

### `discovery-submission-badges`

```json
{
  "version": 1,
  "publishedAt": "2027-01-01T09:30:00.1234567Z",
  "entries": [
    { "submitter": "<hash>", "count": 2 },
    { "submitter": "<hash>", "supervisors": ["<hash>", "<hash>"], "count": 1 }
  ]
}
```

- `<hash>` is the lower-case hex SHA-256 of the UTF-8 bytes of the Auth0 `sub`. Raw subjects, ids and comments are not published.
- `count` is the number of submissions in status Pending, ApplyFailed, PartiallyApplied or Applying with that submitter and supervisor list.
- `supervisors` is omitted when any supervisor may review. No entries means `"entries": []`.

The caller's count (the same rule as `DiscoverySubmissionRules.CanReview`). `supervised` means the token has `curate:supervised`:

1. Admin (`admin` and not supervised): the sum of every `count`.
2. Else supervisor (`supervise` and not supervised): with `me` = hash of the caller's `sub`, the sum of `count` where `submitter != me` and (`supervisors` is absent or contains `me`).
3. Else: no submission badge.

### `discovery-hold-badges`

```json
{ "version": 1, "publishedAt": "2027-01-01T09:30:00Z", "expiresAt": ["2027-01-29T08:00:00Z", "2027-01-31T09:30:00Z"] }
```

One UTC time per open hold (Cosmos `_ts` + `ttl`). The count is the number of entries later than now, because holds expire with no write. Shown to callers allowed `GET DiscoveryCuration/holds` (`curate`).

### `pending-submission-badges` (#2331)

```json
{ "version": 1, "publishedAt": "2027-01-02T09:30:00Z", "staged": ["2027-01-16T09:30:00Z"], "awaitingSupervisorReview": [] }
```

One UTC expiry per staged submission waiting in that state; the count is the number of entries later than now. Shown to
callers who read every pending item (`curate` without `curate:supervised`, `supervise` or `admin`): the sum of both
lists. A `Committing` item is not counted, including one a crashed or refused commit left there that still needs a
retry. Republished after every staged-submission write (Api) and at the end of every Discovery run. Key override:
`content:PendingSubmissionBadgesKey`.

**Push.** When a new staged item is first saved and its submitter is not a full curator (`submit` or
`curate:supervised`), one push goes to the existing subscriptions (title `New pending submission`, tag
`pending-submissions`, link `/pending`). Switch `discoveryReviewNotifications:PendingSubmissionsEnabled` (code default
off, bicep `'true'`). Best effort; the wait is bounded by `PushTimeout`.

### Not yet published, backfill and staleness

- A missing object means **unknown**, not zero. The reader says so and does not fall back to Azure on every poll. Treat an unrecognised `version` the same way.
- Backfill: the Discovery function republishes both objects at the end of every run, so the first scheduled run after deploy publishes the existing data. Any submission or hold write also publishes its object. No script or manual step.
- Publishing is best effort (10 second limit, errors logged as `Failed to publish discovery badge data`). A missed publish leaves the old object until the next write or Discovery run.
- Writes on different instances can overlap: the HTTP and apply-queue functions may run on separate ones, and publishing is ordered only within an instance, so the older snapshot can be the one left in R2 even though both publishes succeeded. The reader must treat a count as possibly stale until the next write or Discovery run.
- Bulk conversion of held submissions to staged (`ConvertHeldToStaged`) publishes once per submission it claims, so that request is slower in proportion to the number held.
