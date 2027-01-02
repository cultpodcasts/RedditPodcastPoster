# Staged submissions (entry doc)

Epic #1211 (option A, phase 1), rollout docs #1687 (flag flip #1954). Decision record: [ADR 0007](adr/0007-staged-submissions-container-and-lifecycle.md).
Staging sits behind the Function app setting `submitStaging__Enabled` (config key `submitStaging:Enabled`), **off by default**. With it off, staging itself does not run and the read routes (GET, list), `promote` and supervisor routes (`approve`, `return`, `bulk-approve`, `commit-high-confidence`) answer 404, as does a supervised curator's Add (#1849). A full curator's **commit** and **discard** of an already-pending item are flag-independent (#1844). Nothing else, including reads of one's own items, works with the flag off.
This page describes what is on `main`; items still open are listed under [Rollout status](#rollout-status-20-dec-2026) and are not described as shipped.

## What it is

A submit used to write to the catalogue immediately, which created unwanted podcasts and episodes. With staging on, a submit is **held** in the
`StagedSubmissions` Cosmos container until a curator confirms Add (kind and parent). Nothing touches the catalogue while an item is staged.

- Model: `StagedSubmission` (`RedditPodcastPoster.Models/StagedSubmissions`). Sources: `Website`, `Discovery`, `SignedOutQueue` ([promote](#promote-a-signed-out-queue-url-2019)).
- States: `Staged`, `AwaitingSupervisorReview` (a SupervisedCurator's Add), `Committing` (a five-minute lease), `Committed`, `Discarded`.
  A supervisor return sends the item back to `Staged` and is kept as a `returns[]` history entry (not a state).
- Expiry is Cosmos per-item `ttl`, recomputed from the state on every write (`StagedSubmissionTtl`): pending (Staged, AwaitingSupervisorReview, Committing)
  **14 days** from the last write, so Close keeps an item resumable for two weeks; Committed or Discarded **7 days** (idempotent retries and audit), then purged.
  `expiresAt` on the read model is `updatedAt` plus that ttl.
- Atomic staging (#1698): each normalised URL is claimed for 120 seconds in `StagedSubmissionClaims` (`IStagedSubmissionClaimStore`) while staging, then released.
- Containers: `StagedSubmissions` (partition `/id`, `defaultTtl: -1`, opt-in per-item ttl) and `StagedSubmissionClaims`, both created by `Infrastructure/cosmos-db.bicep`.
  Backups: `StagedSubmissions` is in CosmosDbDownloader backups; `StagedSubmissionClaims` is not (leases only). Neither is in `cultpodcasts-ds`, DatabasePublisher, PublishR2 or search.
  See [deployment.md](deployment.md#provision-before-code-required-cosmos-settings).

## Routes (Azure `api-infra`, `StagedSubmissionsController`)

CQRS ([`Cloud/Api/architecture.md`](../Cloud/Api/architecture.md#cqrs)): queries return the read model, commands return an acknowledgement or a command outcome and never the document.
After a command the client GETs the item. With the flag off the **read** routes (GET, list) and the supervisor routes (`approve`, `return`, `bulk-approve`, `commit-high-confidence`) answer **404 before any auth check**. **A full curator's commit and discard do not depend on the flag** (#1844), so a pending item can still be committed or discarded; the committer's `Commit` never returns `Disabled`. A **supervised curator's Add** (`curate:supervised` on `commit`, `SubmitForSupervisorReview`) is **rejected with the flag off** (#1849): the committer returns `Disabled` with a message and the route answers **404** with the `Disabled` outcome body, the same status as flag-off approve and return. Nothing is saved, so no `AwaitingSupervisorReview` item that nobody can read, approve or return is created. **Flag-off commit needs `If-Match`** (428 without), and the ETag normally comes from the GET (or list) that 404s with the flag off, so a flag-off commit only works for clients already holding an ETag from an earlier read or list.

| Route | Kind | Scopes | Notes |
| --- | --- | --- | --- |
| `GET StagedSubmissions/{id}` | Query | `curate`, `curate:supervised`, `submit`, `supervise` | `StagedSubmissionDto`. A submitter or supervised curator reads only their own item; another subject's item is 404 (never 403). Also sets the `ETag` response header. |
| `GET StagedSubmissions?state=&mine=` | Query | as above | A submitter's or supervised curator's list is always their own; a curator's or a `supervise` caller's defaults to every item (`mine=true` narrows). Unknown `state` is 400. |
| `POST StagedSubmissions/{id}/commit` | Command | `curate`, `curate:supervised` | Needs `If-Match` (428 without) and a body (`kind`, `parent` as `existing` + id or `new` + draft name, optional `edits`, `languageDecision`, `identityDecision`). `curate` commits; a caller with `curate:supervised` (with or without `curate`) never commits: their own item moves to `AwaitingSupervisorReview`, anyone else's is 403. |
| `POST StagedSubmissions/{id}/discard` | Command | `curate`, `curate:supervised`, `submit` | Body `reason` optional; stored when given (`return` still requires one). A submitter or supervised curator discards only their own item. A `supervisorCreates` item is discarded only by one of the recorded supervisors or an `admin` (the rule for creating it); anyone else who can see it gets 403. 202 empty. |
| `POST StagedSubmissions/{id}/approve` | Command | `supervise`, `admin` | Needs `If-Match`. Runs the normal commit with the stored decision. See [recorded supervisors](#recorded-supervisors). |
| `POST StagedSubmissions/{id}/return` | Command | `supervise`, `admin` | Needs `If-Match` and a non-blank `reason`. Back to `Staged`, decision cleared. |
| `POST StagedSubmissions/bulk-approve` | Command | `supervise`, `admin` | Up to 50 distinct items, each with its own ETag; 200 with one outcome per item. See [staged-submission-bulk-approve.md](staged-submission-bulk-approve.md). |
| `POST StagedSubmissions/promote` | Command | `curate` (supervised curators included) | Body `url`. See [promote](#promote-a-signed-out-queue-url-2019). |
| `POST StagedSubmissions/promote/preview` | Query | `curate` | Body `url`. What the link is and what a promote would do; writes nothing. See [preview](#preview-a-promote-2172). |
| `POST StagedSubmissions/commit-high-confidence` | Command | `curate` only | "Add all high-confidence": Discovery items with a High-confidence guess and a settled kind and parent. A `supervisorCreates` pick is included only for a recorded supervisor (with `supervise`) or an `admin`; for anyone else it comes back skipped with the reason. 200 with one outcome per item. Each row has `stagedSubmissionId`, `outcome`, `committed`, `skipped`, `reason`, and an attempted row also the `kind`, `parentId`, `childId` and `parentCreated` a single Add returns (#2340). |

Roles: **Submitter** (`submit`) stages and reads or discards their own; **Curator** (`curate`) commits; **SupervisedCurator** (`curate:supervised`, which decides even alongside `curate`) never commits ([below](#supervised-curators-never-commit-2021));
**Supervisor** is `supervise` or `admin` (admin implies supervise, Jon 12 Dec 2026), and a caller holding `curate:supervised` is never a supervisor, even with `supervise`.
`supervise` is a read scope (#1867): a supervisor holding only `supervise` can GET and list any item (and receives `submittedBy`); it widens no write. Scopes are read from the `permissions` claim or the space-delimited OAuth `scope` claim. Permissions: [Auth0 map](../../website/cultpodcasts/docs/auth0-roles-and-permissions.md).

### Recorded supervisors

When a supervised curator sends an item for review, the item records the supervisors named on their sign-in (the `https://api.cultpodcasts.com/supervisors` claim), as a held Discovery submission does. Only those supervisors, or an `admin`, may `approve`, `bulk-approve` or `return` it; anyone else gets 403. With none recorded, any supervisor may.

### Supervised Discovery picks (#2253)

With the flag on, a supervised submitter's Discovery picks are staged directly
([request and outcomes](discovery-curation-api.md#supervised-submit-with-staging-on)). Each item is
`source: Discovery`, `permission: curate:supervised`, and carries:

- `supervisorCreates: true`. There is no supervised curator's Add to approve, so the item is created with an ordinary
  `commit` by a `supervise` or `admin` caller who also holds `curate`: one of the submitter's
  [recorded supervisors](#recorded-supervisors), an admin, or any supervisor when none is recorded. Anyone else gets 403.
- `submitterNotes`: `submissionNote`, `confidence`, `note`, `languageCode`, `languageNote`, `nonCanonicalSubjects`,
  `suggestedSearchTerms`, `flaggedWrongSubjects` and `subjectSuggestions`. Advisory only; nothing in it is applied yet.

### A curator's own submit wins over a waiting item (#2339)

When a full curator (`curate`, not `curate:supervised`) submits a link that is already waiting (`Staged` or
`AwaitingSupervisorReview`), their submission wins, whoever staged the waiting item.

- With the `X-Submit-Staging` header a new item is staged as theirs and the waiting one is closed. The new item takes the
  waiting item's other platform links (so the commit attaches them) and its submitter notes. Their own unsupervised item is
  not replaced: it is returned to them.
- Without the header, or when a header submit runs immediately (enrich, already exists), every waiting item for the link is
  closed once the link is added, their own included. Other platform links and notes held by a closed item are **not**
  carried to the catalogue on this path.

A closed item is `Discarded`, reason "Added by a curator's own submit of this link." A `Committing` item is already being
added and is left alone. Supervised curators and submitters are unchanged, an agent's Discovery pick never closes a waiting
item, and this gives no right to add other people's items from /pending.

### Curator choices (#2253)

`PUT StagedSubmissions/{id}/choices` (command, `If-Match`) saves what the curator chose for the episode. It replaces the whole set; an empty body `{}` clears it. Read the item again for the new `etag` and `choices`.

| Property | Effect when the episode is created |
|---|---|
| `keepAsPodcast` | `true` marks the episode keep-as-podcast (#2195). |
| `addSubjects` / `removeSubjects` | Added to, or taken from, the matched subjects. Removed subjects are remembered so enrichment does not add them again. |
| `searchTerms` | Single terms added to the episode's comma-separated search terms. A comma splits an entry. |
| `language` | A supported code, or `en` for English. Omitted keeps the language the episode is created with. It does not answer the language gate: `languageDecision` is still needed when the scrape holds a language. |

- Who: a caller with `curate` and without `curate:supervised`. On a supervised submitter's item (including `supervisorCreates`) they must also be one of the submitter's supervisors, or an admin.
- State: `Staged` or `AwaitingSupervisorReview`.
- Answers: 202 saved; 400 unsupported language or a subject both added and removed; 403 not permitted; 404 not found; 409 being committed or finished; 412 stale `If-Match`; 428 no `If-Match`.
- A Discovery "Keep as podcast" answer (`kindDecisions[resultId] = "continue"`) is saved as `keepAsPodcast` when the result is staged, for a curator's submit, a supervisor's apply or retry, and a supervised submitter's picks (#2284). It is saved only on an item guessed to be a podcast episode. If an active item already holds the link, a curator's answer is added to it, unless the item is a supervised submitter's. Held submissions do not store the submitter's answers, so converting them adds none.
- Every commit route (commit, approve, bulk) applies the saved choices. They apply to podcast episodes only: committing another kind while choices are saved answers `InvalidDecision`.
- Does not depend on `submitStaging`.

### Supervised curators never commit (#2021)

Jon, 23 Dec 2026. A supervised curator also holds `curate`, so every write below tests `curate:supervised` first.

- **Add** (`commit`): goes to supervisor review, and only for an item they staged themselves (403 otherwise). With staging off: 404 `Disabled`.
- **Submit URL**: always staged and recorded as supervised. It is refused with 400 `{ rejected: true, message }`, writing nothing, when staging is off, or when the submit would not be staged (the link is already in the catalogue or would enrich an item).
- **Add all high-confidence**: 403.
- Out of scope: direct episode, podcast and catalogue edits and creates, which `curate` still allows.

### Read model: `etag` (#1817 / #1829)

`StagedSubmissionDto` carries the item's Cosmos ETag as `etag` (single GET and every list item; omitted when the stored item has none). The single GET also sets the same value as the
`ETag` header. Send it back verbatim as `If-Match` on commit, approve and return, and as `items[].etag` on bulk-approve. A stale or wrong ETag is 412 (`Conflict`). The client never has to guess it.

### Read model: `guess`, `scraped`, `owner`, `proposedParent` (#1845 / S8d)

`StagedSubmissionDto` (single GET and every list item) also carries what the Add dialog (website #756) and the pending page (#757) need. Query only: no command changes, and visibility is unchanged (a submitter or supervised curator reads only their own item, another subject is 404).

| Field | Shape | When omitted |
| --- | --- | --- |
| `guess` | `{ kind, confidence, reasons? }` (`kind`: `Episode`, `TvShowEpisode`, `Film`, `NewsReport`; `confidence`: `Low`, `Medium`, `High`) | no guess stored; `reasons` omitted when empty. `alternatives` stay server-side |
| `scraped` | the stored scrape summary: `title?`, `description?`, `showName?`, `publisher?`, `release?` (UTC `Z`), `duration?` (`hh:mm:ss`), `explicit?`, `madeAsFilm?`, `image?`, `services` (always an object), `language? { detected?, hold? { code?, name?, signals[] } }`, `identity? { target?, query?, candidates[] }` | always present; unset members omitted |
| `owner` | `{ title?, spotifyShowId?, applePodcastId?, youTubeChannelId? }` | the URL has no platform owner; unset ids omitted |
| `submittedBy` | `{ subject, permission }`: the opaque Auth0 subject of the submitter and the permission it submitted under (#1867) | a Submitter-only caller (scope `submit`, no curate or supervise): never sent, not even for their own item. Curators, supervised curators and supervisors always get it |
| `proposedParent` | `{ mode, kind, id?, name?, draft? { name, publisher?, language? }, candidateIds? }` (`mode`: `Existing`, `New`, `Ambiguous`; `kind`: `Podcast`, `TvShow`, `NewsOrganisation`, `NewsShow`) | none proposed (a film) |

Names are camelCase, enums are strings, null members are omitted (WhenWritingNull). **Not exposed:** the rest of `submitter` (supervised flag and supervisor subjects), `decision`, `commit`, `discoveryResultId`, `discardedBy`, `ttl`, claims and `guess.alternatives`.
**List items omit `scraped.description`** (the full text is several KB and the list is unpaged); the single GET keeps it. Identity candidates also carry an optional `description`.
`scraped` is the stored summary, never a raw scrape payload. It exposes the whole summary because the Add dialog header, the kind forms and the inline language and identity prompts are built from every part of it; the cost is limited by the list omission above.

Companions: Api#351 (Worker routes) passes these fields through unchanged, and website #756 and #757 consume them. Deploy order RPP, then Api, then website. `scraped` (with `services`, `returns`, hold `signals` and identity `candidates`) is **required** in the schema: Api#351 Worker fixtures and website #756/#757 fixtures of a staged item must include it after the contracts bump, or Zod parsing fails. Submit-only callers see `guess.reasons`, `owner` and `proposedParent` on their own items (curation hints, no PII or internal subjects).
Regenerated TypeScript contracts need a `contracts/package.json` release-line bump follow-up (the publish workflow assigns the patch).

### Command outcomes

A commit, approve or return answers `{ outcome, kind?, parentId?, childId?, claimantId?, claimantKind?, parentCreated, message?, urls? }`. Status mapping: `Committed`, `AlreadyCommitted`, `AwaitingSupervisorReview`, `Returned` are 202;
`Conflict` (ETag) 412; `InProgress` (a fresh Committing lease) 409; `NotPermitted` 403; `NotFound` and `Disabled` 404; `Rejected` 422; `AlreadyExists`, `NotStaged`, `Cancelled` 409; anything else (decision or parent problems) 400.

**Commit body and parent kind (#1861).** The body carries `kind` and `parent` only; the server derives the parent kind from `kind`: `Episode` files under a podcast, `TvShowEpisode` under a TV show, `NewsReport` under a news organisation (a news show is not chosen by this body). `parent` is required for those three kinds (`existing` + `id`, or `new` + `draft.name`). A `Film` takes **no** `parent`: sending one is refused with 400 and the `InvalidDecision` outcome (`A film has no parent.`) before the committer runs. A body error (unknown kind, missing or malformed parent) is answered in the same outcome shape (`{ outcome: "InvalidDecision", message }`), a superset of the old `{ message }` body.

**Claimed owner (#1861).** When a new TV show or news organisation is refused because its Spotify, Apple or YouTube owner already belongs to a podcast or another parent, the 422 `Rejected` outcome also carries optional `claimantId` (that holder's id) and `claimantKind` (`Podcast`, `TvShow`, `NewsOrganisation`, `NewsShow`) so the client can link to it. Both are omitted for every other outcome, and when several podcasts hold the owner (no single claimant to link to). Nothing is written on this refusal.

**Contracts (#1861).** `StagedSubmissionCommitRequest` (with its parent, draft and edits), `StagedSubmissionCommitOutcomeDto` (with the per-URL DTO) and the submit acknowledgement `SubmitUrlStagedResponse` are `[ExportContract]` types in `@cultpodcasts/contracts`. Every request key is optional on the wire. The identity candidate key (`selectedIdentityKey`) is **not** accepted on commit yet: it is a deferred decision (the website offers only "Continue as submitted").

### Per-URL outcomes (#1686 / #1828)

Committing attaches **every** stored URL (`normalisedUrls`), not only `submittedUrl`, with one outcome per other URL in `urls`: `Attached`, `Conflict`, `NotMatched`, `Failed`.
A conflicting or failed URL never aborts the others or the commit (Jon, 12 Dec 2026). `Conflict` also covers a URL that carries a **different service id** than the committed item already holds for that
service (#1828 / #1830): it cannot be stored on the item, so it is left alone. Detail and flowchart: [staged-submission-commit-urls.md](staged-submission-commit-urls.md).

### Submit lookup: `staged` and `owner` (#1813 PR B / #1851)

`GET api/SubmitUrl?url=` (scopes `curate`, `submit`) gains two optional fields **only while the flag is on**. With the flag off the response is exactly the pre-staging one and neither the staged repository nor the owner router is called. The lookup stays a query: it reads and never writes. The lookup DTOs are not `[ExportContract]`, so their wire shape is documented here (the staged-submit acknowledgement below is exported, #1861).

```json
{
  "known": false,
  "kind": "podcast-service",
  "staged": { "id": "5b0c0c1e-0d3f-4c7e-9a52-3c1f5f0f9b11", "kind": "Episode" },
  "owner": {
    "title": "Some Channel",
    "ids": { "youTubeChannelId": "UCxxxxxxxxxxxxxxxxxxxxxx" }
  }
}
```

- `staged { id, kind }`: an active item (Staged, AwaitingSupervisorReview, Committing) exists for the normalised URL (`StagedSubmissionUrlNormaliser`). `kind` is the item's `guess.kind` (omitted when it has none). Visibility matches `GET StagedSubmissions/{id}`: a `curate` or `supervise` caller sees any item (the lookup route itself admits only `curate` and `submit`), anyone else, supervised curators included, only their own (non-blank subject), and `staged` is omitted otherwise. A rejected link (BBC News) never has one.
- `owner { title, ids }`: only when the link is **unknown** (`known: false`), not `ambiguous`, not `rejected`, a Spotify, Apple or YouTube podcast-platform link, and `IEpisodeUrlRouter.RouteByOwner` finds **no podcast and no news organisation / TV show**. `ids` has the `StagedSubmissionOwner` shape (`spotifyShowId`, `applePodcastId`, `youTubeChannelId`, each omitted when absent) and is derived server-side only, never from the client. `title` is the YouTube channel title; it is `null` for Spotify and Apple (Jon, 2026-12-16). `RouteByOwner` calls provider APIs, so a flag-on lookup of an unknown platform link costs those calls; if it throws, `owner` is omitted, the lookup still answers 200 and a Warning prefixed `SubmitLookupOwnerFailed:` is logged.

`staged` is per caller: the Worker (Api#352) must not cache or share a flag-on lookup response across users (a shared cache would leak one submitter's staged id to another).

Tests: `FunctionHost.Tests/BusinessRules/SubmitUrl/SubmitUrlLookupStagedOwnerRules.cs`.

**Submitter privacy choice (#1867).** The stored submitter holds only the Auth0 subject (an opaque id such as `auth0|...`, no name or email) and the permission. `submittedBy` exposes exactly those two: the least that lets a curator tell submitters apart and look one up in Auth0. It is sent only when the caller is a curator or supervisor (`curate`, `curate:supervised`, `supervise`); `submittedBy.permission` is exactly one of `curate` (submit URL by a curator, or a discovery hold), `curate:supervised` (a supervised curator's review item) or `submit` (any other token on submit URL); it is never `admin` or `supervise`. A `submit`-only caller sees just their own items and receives no `submittedBy`, so no other user's submitter data reaches a Submitter. `supervise` already reads the list and GET; write and approve scopes are unchanged. Bulk-approve for supervisors is out of scope.

## Promote a signed-out queue URL (#2019)

A signed-out submit lands in the Worker's D1 `submissions` queue. `POST api/StagedSubmissions/promote` with `{ "url": "..." }` (absolute http or https; nothing else from the row is sent) stages it with `source: SignedOutQueue`, under the curator's subject with `permission: curate` (a supervised curator's is recorded as supervised, below). The plan, guess and language and identity holds are those of a website submit.

Jon's decisions, 23 Dec 2026: a dedicated route that is 404 with the flag off and never submits immediately; a link already in the catalogue writes nothing, even where a submit would enrich it; anyone with `curate` may promote, supervised curators included.

**Supervised curators are staged for a supervisor** (Jon, 23 Dec 2026). A caller who also holds `curate:supervised` is recorded as `permission: curate:supervised`, supervised, so no direct commit takes the item, by them or anyone else; only a supervisor's approval of a reviewed item commits it. Promote itself only stages. Their Add sends the item to supervisor review ([below](#supervised-curators-never-commit-2021)).

The answer is a command outcome `{ outcome, staged?, message? }`, never the document:

| `outcome` | HTTP | `staged` | Meaning for the queue row |
| --- | --- | --- | --- |
| `Staged` | 200 | `{ id, kind, confidence }` | Staged now: mark it promoted. |
| `AlreadyStaged` | 200 | `{ id, kind, confidence }` | An active item (anyone's) holds the URL: mark it promoted. |
| `AlreadyInCatalogue` | 200 | omitted | Already stored, or its owner is removed: mark it promoted. |
| `Rejected` | 422 | omitted | Refused (BBC News and other refusals), an ambiguous parent name, a link that can never be resolved (unsupported site, a show or channel link, a YouTube video or Spotify episode the platform says it does not have; an Apple episode that cannot be found still fails and can be retried, as Apple's lookup does not say whether it was asked), or nothing found to add: keep it; `message` says why. |
| `InProgress` | 409 | omitted | Another request holds the staging claim: keep it and retry. |

A lookup that could not be made (provider error, quota) is not `Rejected`: the request fails and can be retried.

A body without a usable `url`, or a token without a subject, is 400 `{ message }`. Marking the row is the Worker's job (Api#353). Stored links are checked under every recognised service key, streaming services included, on films (and film and TV show trailers), TV episodes, news reports and podcast episodes, whether or not `submitContentTypes:Enabled` is on.

## Preview a promote (#2172)

`POST api/StagedSubmissions/promote/preview` takes the body of a promote and runs the same checks, plan-only: nothing is claimed, staged or saved. It is 404 with the flag off.

It answers 200 with `outcome` (`NewItem`, `AlreadyInCatalogue`, `AlreadyAwaitingReview`, `Rejected`, `Unknown`), `readable`, `title`, `publisher`, `thumbnail`, `contentKind`, `existing` (the stored item), `submitWouldAddLink` (a direct submit would add the link to it; a promote never does), `parent` (where a new item would be filed), `stagedSubmissionId`, `needsAnswers` (`language`, `identity`) and `message`. A link whose details cannot be read has `readable: false` and a message. Each call may spend platform lookups, so a client should ask once per distinct URL.

## Flag-flip monitoring

Jon decided (#1864/#1866) to keep the fail-closed 400 for a non-`curate` token with no subject when `submitStaging:Enabled` is on, and to "see what fails". After the flag is turned on, watch App Insights Warning-level logs and 400 responses on `POST submit` and record what fails (which callers, which tokens), then decide whether the fail-closed rule needs changing.

## Jon's hard rules (recorded on #1687)

- A parent created by steering never gets index-all-episodes: the server forces it off, with no include-title regex.
- YouTube steering claims the channel only (no playlist).
- BBC `/news/` links are rejected and pointed to BBC iPlayer or the BBC News YouTube channel (`BbcNewsSubmitRejection`).
- Spotify or Apple links with an unknown owner preselect **podcast episode**.
- New date-times are UTC ISO-8601 `Z`; a date-only release stays midnight UTC ([utc-datetime-contract.md](utc-datetime-contract.md)).

## Flag behaviour and rollback

| Flag | Behaviour |
| --- | --- |
| Off (default) | `IStagedSubmissionService.Stage` runs today's immediate submit unchanged. The **read** routes (GET, list) and the supervisor routes (`approve`, `return`, `bulk-approve`, `commit-high-confidence`) answer 404 before auth, and the committer's approve and return return `Disabled`. **A full curator's commit and discard still work** on pending items (#1844); a supervised Add is rejected (404, `Disabled`, #1849). Discovery curation uses its non-staged ingest. |
| On | Stage-capable callers hold submits in `StagedSubmissions`; the routes above are live. |

**Rollback is flag off** (through bicep, see [deployment.md](deployment.md#submit-staging-rollout-1687)). Pending items are **not deleted** and expire on their own (14 days). **While the flag is off they can still be committed (full curator commit only; a supervised Add is rejected, #1849) and discarded** (Jon, #1687 decisions, #1844), but cannot be read (GET and list 404) or approved, returned or bulk-approved by a supervisor. Reads and supervisor actions return when the flag is turned back on, if the items have not expired.

Only the **Api host** reads the flag in production: `UrlSubmission` (`AddUrlSubmission`) is registered by `Cloud/Api` and the console `SubmitUrl`; the Discover and Indexer hosts do not register it.

Submissions already held when the flag goes on are converted by `POST DiscoverySubmissions/convert-to-staged` (`admin`); see [the Discovery curation API](./discovery-curation-api.md#post-discoverysubmissionsconvert-to-staged).

## Submit with staging (`POST api/SubmitUrl`, #1813)

`POST api/SubmitUrl` (scopes `curate`, `submit`) stages the submit when the request carries the header **`X-Submit-Staging: 1`** (exactly `1`; `0`, `true`, blank or no header leave a `curate` caller's staging off; `curate:supervised` is always staged, below) **and** `submitStaging:Enabled` is on.
The controller reads the header and sets a server-only `StageRequested` on the domain request; a body field can never request staging. With the flag off (except for a supervised curator, who is then refused), or for an unsupervised `curate` caller without the header, the submit is exactly the immediate submit and no `staged` key is returned. A caller without `curate`, or holding `curate:supervised`, is staged regardless (below).

- **Outcome** (HTTP 200): `{ "staged": { "id": "<guid>", "kind": "Episode|TvShowEpisode|Film|NewsReport", "confidence": "Low|Medium|High" } }` and nothing else. It is a command acknowledgement (CQRS): the client GETs `StagedSubmissions/{id}` for the item. `kind` and `confidence` are the stored guess (`StageOutcome.Guess`). An unrecognised Spotify or Apple owner stages as `Episode` with `Medium`; no signals stage as `Episode` with `Low`.
- **Attribution.** The staged item is attributed to the caller's subject with `permission: curate:supervised` when the token holds `curate:supervised` (whatever else it holds), `curate` when it holds `curate`, otherwise `submit`. A token with no subject is refused with 400 (never an immediate submit).
- **Duplicates.** The same subject staging an already-staged link gets the same `staged` body (idempotent). Another subject's active item: a full curator's submit replaces a `Staged` or `AwaitingSupervisorReview` one and gets their own new id ([own submit wins](#a-curators-own-submit-wins-over-a-waiting-item-2339)); only a `Committing` item is returned with its id; a `submit`-only caller cannot read it, so it gets 409 `{ "message": "This link is already awaiting review." }` with no id. A lost staging claim (another request is staging the link) stays the existing 400 rejected disposition for now.
- **Immediate outcomes.** Enrich, already-exists and removed (no plan to stage) run the identical post-submit path as the flag-off submit: the normal success body, search indexing and the same refusals. A BBC News page answers the flag-off 400 `{ contentKind: "NewsReport", rejected: true, message }`.
- **Decisions are not applied at stage time.** `languageDecision`, `identityDecision`, `selectedIdentityKey` and `serviceLinkConflict*` on a header-on request are ignored (the answers are given when the item is committed); a `cancel` answer still short-circuits to `cancelled` with nothing staged.
- **Forced for non-curate callers (#1864, Jon 17 Dec 2026).** With `submitStaging:Enabled` on, the server stages every `POST api/SubmitUrl` from a caller **without the `curate` scope** (a `submit`-only caller, or `curate:supervised`), whatever the header says (absent, `0` or `1`): `PostSubmitUrlHandler` sets `StageRequested` for them, so the header is never trusted to opt a non-curator out. A caller holding `curate` and not `curate:supervised` keeps the opt-in: header `1` stages, no header is the immediate submit. A forced caller whose token has no subject is refused with the existing 400 ("Staging a submit needs the submitting caller's subject."), never submitted immediately. With the flag off nothing is forced and the submit is as before, except that a `curate:supervised` caller is refused with 400 rather than submitted immediately. The staged `{ staged }` response and the 409 shapes are unchanged. Other direct-ingest entries: `POST DiscoveryCuration` needs `curate` and already stages when the flag is on (a supervised curator's call is [staged](#supervised-discovery-picks-2253), not ingested); `SubmitUrl/prepare`, `SubmitUrl/extract` and the lookup `GET` write nothing to the catalogue. Nothing else is left bypassing staging.
- Pre-submit validation (parent target, podcast name lookup and its 409 candidates, BBC rejection) runs before staging, exactly as for an immediate submit.

## Rollout status (20 Dec 2026)

Jon, 20 Dec 2026 (option A on #1687): #1687 delivers the docs; the flag flip is the separate ticket #1954 (draft PR, Jon merges); the smoke checklist is on epic #1211 and Jon runs it.

| Slice | Ticket | State on `main` |
| --- | --- | --- |
| RPP model, container, service, commit, routes, discovery staging, bulk approve (S1 to S9) | #1678 to #1686, #1802, #1803, #1805 | Merged (children closed). |
| Worker staged routes (`/staged-submissions` GET, list, commit, discard, approve, return, commit-high-confidence) | Api#351 (PR 386), Api#406 | Merged. The Worker has **no** `bulk-approve` route (the Azure route `StagedSubmissions/bulk-approve` has no Worker proxy in `registerOpenApiRoutes.ts`). |
| Worker `POST /submit` header passthrough and lookup `staged`/`owner` | Api#352 (PR 391) | Merged. |
| Website Add dialog, pending page, discovery links | website #756, #757 (and #755) | Merged. |
| Flag flip `submitStaging__Enabled` | #1954 | `true` in `Infrastructure/functions.bicep`. Merging that change to `main` runs provision, which turns the flag on for the Api host. |
| Phase 2: signed-out D1 queue promote | #2019 (RPP), Api#353 (Worker), website | RPP route `POST StagedSubmissions/promote`; Api proxy `POST /signed-out-submissions/:id/promote` on Api `main`; website not checked (not part of this rollout). |

"Merged" is the state of `main`. Whether each repo is **deployed** was not checked for these docs; the deploy order is RPP, then Api, then website ([deployment.md](deployment.md#submit-staging-rollout-1687)).

## Smoke test

Jon runs it (agents run none and flip nothing). The checklist is posted on epic #1211. It needs the flag **on** for the app under test, which is the #1954 change (or an app setting Jon sets by hand on a non-production app); with the flag off only a pending item's commit and discard work, by design. Order: RPP, Api, website deployed first.

1. **Stage and commit each kind.** As a Curator submit a link for each of Episode, TvShowEpisode, Film, NewsReport (`X-Submit-Staging: 1`, which the website sends). Expect `200 { staged: { id, kind, confidence } }` and nothing in the catalogue. Commit each in the Add dialog; a Film takes no parent. Expect 202 `Committed` and the item in the catalogue.
2. **R2 steer.** Stage an unrecognised YouTube channel link, steer to a new news organisation or TV show, commit. Expect a new parent with index-all-episodes **off**, no include-title regex, channel claimed with no playlist. Repeat with a Spotify or Apple link of an unknown owner: preselected kind is podcast episode. A link whose owner a podcast already holds is refused 422 with `claimantId`.
3. **Close and resume.** Close the Add dialog; expect "Saved as pending" with Resume and the item on `/pending` (14-day expiry). Resume reopens the same item with a fresh ETag.
4. **Discard.** Discard (a reason is optional); expect an empty 202 and the item gone from `/pending`.
5. **Submitter.** A `submit`-only user submits (staged whatever the header says, #1864): "Submitted for review"; sees only their own items, with no `submittedBy`; cannot commit. A second Submitter staging the same link gets 409 "This link is already awaiting review."
6. **SupervisedCurator.** Sign in as a user with `curate` + `curate:supervised`, Add an item: it must end `AwaitingSupervisorReview`, **not** `Committed`. (The website's commit call requests scope `curate` only, `staged-submission.service.ts`; confirm the token Azure sees decides this correctly.) Then as Supervisor approve one item and return another with a reason; a stale ETag gives 412.
7. **Discovery staged.** Submit from Discovery: the result says `Staged` with a staged id, the snackbar offers Resume or Pending, and "Add all high-confidence" commits only High-confidence Discovery items (Curator only).
8. **Backup.** Run CosmosDbDownloader (default, or `--only stagedsubmissions`): `StagedSubmissions` is downloaded; `StagedSubmissionClaims` is not.
9. **Flag off.** Turn the flag off again: GET and list answer 404, a pending item can still be committed (full curator, `If-Match`) and discarded, a supervised Add is refused 404 `Disabled`.

After the flip watch App Insights for the fail-closed 400 ([Flag-flip monitoring](#flag-flip-monitoring)).