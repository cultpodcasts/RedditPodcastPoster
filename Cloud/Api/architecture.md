# Cloud/Api — architecture

Azure Functions HTTP API for Cult Podcasts curation and related operations (`api-infra`). Controllers are thin entry points; business work lives in services; JSON contracts are mapped at the handler edge.

**Audience:** engineers and agents adding or changing API endpoints.

**Related:** [folder = namespace ADR](../../docs/adr/0001-folder-equals-namespace.md) · [Discovery Curation API](../../docs/discovery-curation-api.md) · PR [#911](https://github.com/cultpodcasts/RedditPodcastPoster/pull/911) (handler/service split)

---

## Design principles

| Principle | Detail |
| --------- | ------ |
| **Controller wires HTTP only** | Route, auth roles, deserialize body/query, call `HandleRequest` → handler. No business logic, no Cosmos, no `ToDto`. |
| **Handler maps outcomes to HTTP** | Receives `IHandlerContext` + model + `CancellationToken`. Calls one service method, switches on `*Status` / `*Result`. Queries return `entity.ToDto()` via `ctx.Ok`. Commands return `ctx.Accepted()` with no body, or a command-outcome body. Never the saved aggregate. Does not take `HttpRequestData` or `ClientPrincipal`. |
| **Service owns use-case logic** | Returns `Api.Models` result/outcome types (and domain entities). **Must not** reference `Api.Dtos`, construct response DTOs, or touch `HttpResponseData`. |
| **Models = internal + request shapes** | `*ChangeRequest`, `*Command`, wrappers, `*Result` / `*Outcome` / status enums. Mutation JSON bodies bind to Models (same pattern as `EpisodeChangeRequest`). |
| **Dtos = response (and rare wire) JSON** | `*Dto`, response envelopes, `ApiErrorResponse`. Mapping lives in `Dtos/Extensions` (and `Dtos/Mapping` for non-trivial maps). |
| **Folder = namespace** | `Controllers/PersonController.cs` → `Api.Controllers`. `Handlers/People/…` → `Api.Handlers.People`. Same for `Services/{Area}/`. See ADR 0001. |
| **One verb, one handler, one service** | Prefer `GetPersonHandler` + `IPersonGetService` over multi-verb god types. **Exception (catalogue playables):** `IFilmService` / `INewsReportService` / `ITvShowEpisodeService` intentionally keep Get + Update + thin Delete on one service (pre-existing Get/Update shape; Delete mirrors soft-remove cleanup via `CataloguePlayableSearchSync.AfterHardDelete`). Prefer dedicated `*DeleteService` types (as `IEpisodeDeleteService`) before growing these further. |
| **IHandlerContext at the HTTP edge** | `BaseHttpFunction` builds concrete `HandlerContext` from `HttpRequestData` + principal after auth. Handlers depend only on `IHandlerContext` (`Subject`, `Query`, status helpers). Cancellation tokens stay as separate `Handle` parameters — not on the context. |
| **CQRS at the HTTP boundary** | A command changes state and returns an acknowledgement or a command outcome. It does not return the resource read model. A query returns the read model and changes nothing. See [CQRS](#cqrs). |

---

## Request flow

```mermaid
flowchart LR
    Client[Client / Cloudflare worker]
    Ctrl[Controller]
    Auth[BaseHttpFunction / MemoryProbed<br/>roles + ClientPrincipal]
    Ctx[HandlerContext as IHandlerContext]
    H[Handler]
    S[Service]
    Dom[(Domain repos / libs)]
    M[Models.*Result]
    D[Query ToDto or command ack]

    Client --> Ctrl --> Auth --> Ctx --> H --> S --> Dom
    S --> M --> H
    H --> D --> Client
```

1. **Controller** — `[Function]`, route, `[FromBody]` Models request (when mutating), required roles (`curate`, `admin`, `publish`, …).
2. **Auth base** — `HandleRequest` / `HandlePublicRequest` enforce principal and roles; memory probe wraps execution; constructs `HandlerContext` and passes `IHandlerContext` to the handler.
3. **Handler** — `service.XAsync(...)` → `switch (result.Status)` → queries `ctx.Ok(entity.ToDto())`; commands `ctx.Accepted()` with no body, or a command-outcome body; failures `ctx.NotFound` / `ctx.InternalError(...)`. Never the saved aggregate.
4. **Service** — load/apply/persist via class libraries; return typed result (never DTOs).
5. **Handler edge** — queries: `entity.ToDto()` into `ctx.Ok`. Commands: `ctx.Accepted()` with no body, or a command-outcome body. Failures use `ApiErrorResponse.Failure(...)` via `ctx.InternalError`.

### Exemplar: GET person

```
PersonController.Get
  → GetPersonHandler.Handle(ctx, personName, ct)
      → IPersonGetService.GetAsync → PersonGetResult
      → Ok      → await ctx.Ok(person.ToDto(), ct)     // PersonDto
      → NotFound → ctx.NotFound()
      → Failed  → await ctx.InternalError(ApiErrorResponse.Failure(...), ct)
```
### Exemplar: POST person (command)

```
PersonController.Post
  → [FromBody] PersonChangeRequest          // Models
  → PutPersonHandler → IPersonCreateService
      → PersonCreateResult                    // status only — not PersonDto
  → Accepted → ctx.Accepted()                // 202, empty body
  → client then GET /person/{name}           // PersonDto
```

A command result carries status and command details. It does not carry the saved aggregate.

## Podcast-episode resolver

`PodcastEpisodeResolver` is the one place that turns a **podcast** episode route into an episode and its podcast. Episode get, update, delete, **guid-only** publish (`POST episode/publish/{id}`), and public get all use it for the podcast-episode path. Kind-scoped catalogue publish does **not** (see below). The route decides how the podcast is found.

```mermaid
flowchart TD
    R[ResolvePodcast request] --> N{Route carries?}
    N -- podcast name --> L[PodcastNameAttachLookup.FindByName<br/>case-insensitive, as in podcast get and name-only submit]
    N -- podcast-id --> P[Point reads: episode and podcast by id]
    N -- episode-id only --> I[Episode by id, then its podcast]
    L -- 0 podcasts --> PNF[PodcastNotFound]
    L -- 1 podcast --> U[Point read of the episode in that podcast<br/>missing = no episode, 404]
    L -- several podcasts --> C[Get the episode by id<br/>log a warning with the podcast ids]
    C -- no episode --> ENF[EpisodeNotFound, 404]
    C -- episode podcast is one of them --> OK[Return the episode and that podcast]
    C -- otherwise --> X[Throw PodcastEpisodeMismatchException]
```

- **Name first.** The podcast name narrows the search to one partition. A unique name never triggers a search across podcasts.
- **Same name rule everywhere.** The name is matched case-insensitively with the shared `PodcastNameAttachLookup.FindByName`, the lookup podcast get and name-only submit use, so "which podcasts have this name" means the same on the episode, podcast and submit routes. Rename applies the same case-insensitive rule inline (`PodcastRenameService`).
- **Conflict.** When several podcasts share the name, the episode-id (unique) decides. The episode's podcast must be one of the podcasts with the name; the resolver returns that podcast.
- **Mismatch.** An episode whose podcast is not one of them, or whose podcast no longer exists, means the route and the data disagree. The resolver throws `PodcastEpisodeMismatchException`. The calling service's catch logs it with `LogError(ex, ...)` so it appears in App Insights exceptions, and the handler returns its failure status (500 for `GET episode/{podcast-name}/{episode-id}`), not 404.
- **Unknown id** is a normal not-found (404).
- **Podcast-id and episode-id-only routes** do not use the name lookup and never throw the mismatch exception.
- Only `GET episode/{podcast-name}/{episode-id}` supplies a podcast name, so only it can reach the conflict path. The route name is normalised once, in `ToPodcastEpisodeResolverRequest`.

## CQRS

Standing HTTP standard for every client of this API: Azure Functions (`api-infra`), the Cloudflare Worker, and the Angular app.

| Kind | HTTP | Body |
| ---- | ---- | ---- |
| **Command acknowledgement** | `ctx.Accepted()` → 202 | None. The client loads the resource with GET and binds that body. |
| **Command outcome** | 200 or 202 | What the command did. Not the saved entity as a `*Dto`. |
| **Query** | `ctx.Ok(entity.ToDto())` | The resource read model. The handler changes nothing. |

Example command outcome: `POST episode/{podcastId}/{episodeId}/undo-attach` (#1876, [docs/episode-attach-restore.md](../../docs/episode-attach-restore.md)) returns 202 with `{ episodeId, targetId, name, failureIndexing, targetReverted, unrevertedTargetLinks, unrevertedTargetSubjects }`, never the restored episode or the target.

A write that returns the resource read model is a CQRS breach. A query that changes state is a CQRS breach. Do not add a resource `*Dto` to a command to save a round trip.

---

## Staged submissions

`StagedSubmissionsController` serves the staged-submit routes (`StagedSubmissions`, `…/{id}`, `…/{id}/commit|discard|approve|return`, `bulk-approve`, `commit-high-confidence`, `promote`). `promote` (#2019) stages one signed-out queue URL: flag before auth, `curate` only, never an immediate submit, and a command outcome `{ outcome, staged?, message? }`. Entry doc: [`docs/staged-submissions.md`](../../docs/staged-submissions.md); decision: [ADR 0007](../../docs/adr/0007-staged-submissions-container-and-lifecycle.md).

- **Flag before auth (reads and supervisor routes only).** GET, list, approve, return, bulk-approve and commit-high-confidence first check `submitStaging:Enabled` and answer 404 when off, before `HandleRequest` runs any scope check, so a caller cannot tell the routes exist. **A full curator's commit and discard do not check the flag** (#1844): a pending item stays committable and discardable with the flag off, and the committer's `Commit` never returns `Disabled`. A supervised curator's Add (`SubmitForSupervisorReview`) is rejected with the flag off (#1849): `Disabled`, mapped to 404 like approve and return, nothing saved. Flag-off commit still needs `If-Match`, whose ETag normally comes from the GET that 404s with the flag off. Only the Api host reads the flag.
- **Scopes** are passed to `HandleRequest`: read `curate`, `curate:supervised`, `submit`, `supervise` (a `supervise` caller reads any subject's item and the unscoped list, #1844); commit `curate`, `curate:supervised` (only `curate` commits, `curate:supervised` moves the item to `AwaitingSupervisorReview`, only while the flag is on); discard adds `submit`; approve, return and bulk-approve `supervise`, `admin` (and never `curate:supervised`); `commit-high-confidence` `curate` only.
- **CQRS.** GET and list return `StagedSubmissionDto` (the read model, including `etag`; the single GET also sets the `ETag` header). Commit, approve, return and bulk-approve answer a command outcome (`StagedSubmissionCommitOutcomeDto`, with per-URL `urls`) and never the document; discard answers an empty 202. Writes need `If-Match` (428 without, 412 on a stale ETag).
- **Submit lookup.** `GET api/SubmitUrl` adds `staged { id, kind }` and `owner { title, ids }` behind the same flag (flag off: unchanged, no new dependency used). `SubmitUrlLookupAnnotator` is a query; `staged` follows the GET staged visibility (own submitter or curator), and an owner-lookup failure omits `owner` rather than failing the lookup. See the entry doc.
- **Layers.** The controller stays thin: `IStagedSubmissionService` (stage, read, discard), `IStagedSubmissionCommitter` (commit, approve, return) and `IStagedSubmissionBulkCommitter` live in `RedditPodcastPoster.UrlSubmission/Staging`. Discovery curation stages through `DiscoveryCurationSubmitService` when the flag is on.
- **Submit staging (#1813).** `POST api/SubmitUrl` stages only when `SubmitUrlController` reads `X-Submit-Staging: 1` (set on the domain request as a server-only `StageRequested`, never from the body) (or `PostSubmitUrlHandler` forces it for any caller without the `curate` scope, #1864, and for any caller holding `curate:supervised`, even alongside `curate`, #2021) and the flag is on (with the flag off a supervised curator is refused with 400); it answers a command acknowledgement `{ staged: { id, kind, confidence } }` (200, no resource) and `SubmitUrlService` runs the same post-submit tail for an `Immediate` outcome. See [`docs/staged-submissions.md`](../../docs/staged-submissions.md#submit-with-staging-post-apisubmiturl-1813).
- **Rollout (#1687, flip #1954).** Staging is off until `submitStaging__Enabled` is set (not in `functions.bicep` yet). Each route is a query or a command and nothing else: GET and list (queries) return `StagedSubmissionDto`; commit, approve, return and bulk-approve (commands) return a command outcome; discard answers an empty 202 and `commit-high-confidence` one outcome per item, never the documents. Scopes: read `curate`, `curate:supervised`, `submit`, `supervise`; commit `curate`, `curate:supervised` (a `curate:supervised` caller, with or without `curate`, never commits: the item goes to supervisor review); discard adds `submit`; approve, return and bulk-approve `supervise` or `admin`; `commit-high-confidence` `curate` only. The Worker proxies every route except `bulk-approve`. Smoke checklist: epic #1211.

---

## Folder layout

```
Cloud/Api/
├── Controllers/            Azure Functions entry (namespace Api.Controllers)
├── BaseHttpFunction.cs     Auth + role gates (namespace Api)
├── MemoryProbedHttpBaseClass.cs
├── Ioc.cs                  Composition root — calls AddApi{Area}() helpers
├── Configuration/          HostingOptions, etc.
├── Factories/              ClientPrincipal factory, etc.
├── Resolvers/              e.g. PodcastEpisodeResolver
├── Extensions/             HTTP helpers + ApiAreaServiceCollectionExtensions (DI)
├── Handlers/
│   ├── IHandlerContext.cs / HandlerContext.cs   HTTP edge for handlers (Subject, Query, status helpers)
│   └── {Area}/         Api.Handlers.{Area} — status → HTTP; queries ToDto, commands acknowledge
├── Services/{Area}/        Api.Services.{Area} — use cases, appliers (IService + Service split files)
├── Models/                 Requests, commands, results, outcomes
├── Dtos/                   Response JSON types
│   ├── Extensions/         ToDto() for domain → Dto and outcome → response
│   └── Mapping/            Heavier mappers (e.g. EpisodeDtoMapper)
└── architecture.md         This document
```

### Areas (Handlers and Services stay in sync)

| Area | Typical controllers |
| ---- | ------------------- |
| `Episodes` | `EpisodeController`, `PublishController` (episode publish) |
| `Podcasts` | `PodcastController` |
| `People` | `PersonController` |
| `Subjects` | `SubjectController` |
| `Public` | `PublicController` |
| `Discovery` | `DiscoveryCurationController` |
| `DiscoverySchedule` | `DiscoveryScheduleController` |
| `SubmitUrl` | `SubmitUrlController` |
| `Terms` | `TermsController` |
| `PushSubscriptions` | `PushSubscriptionController` |
| `Homepage` | `PublishController` (homepage) |
| `SearchIndex` | `SearchIndexController` |

---

## Models vs Dtos

| Kind | Namespace | Examples | Bound from HTTP? | Returned as JSON? |
| ---- | --------- | -------- | ---------------- | ----------------- |
| Change / create body | `Api.Dtos` | `EpisodeChangeRequest`, `PersonChangeRequest`, `PodcastRenameRequest` | Yes (`[FromBody]`) | No — controller maps to a Model |
| Command / wrapper | `Api.Models` | `PodcastRenameCommand`, `EpisodeChangeRequest`, `PersonChangeRequestWrapper` | Built in the controller from the DTO | No |
| Result / outcome | `Api.Models` | `PersonGetResult`, `EpisodeUpdateOutcome`, status enums | No | No — handler maps them |
| Response DTO | `Api.Dtos` | `PersonDto`, `PodcastDto`, `SubjectDto`, `EpisodeDto`, `PublicEpisodeDto` | No | Yes via `ToDto` |
| Error envelope | `Api.Dtos` | `ApiErrorResponse` | No | Yes on failure paths |
| Submit-url success shape | `Api.Dtos` | `SubmitUrlResponse` | No | Yes — **only** submit-url flow (do not reuse as generic error) |

**Episode GET by id resolves every kind.** `GET episode/{id}` (and the podcast-scoped GETs) and `GET public/episode/{id}` look up a podcast episode first, then a news report, TV episode or film with that id (`ICataloguePlayableResolver` three-container fan-out; the catalogue migration keeps ids). `EpisodeDto` / `PublicEpisodeDto` carry the additive `IPlayableKindDto` fields from `Api.Models.PlayableKind`: `contentKind` (`Episode` | `NewsReport` | `TvShowEpisode` | `Film`), `parentId`, `parentName`, `slug` and `path` (`CatalogueShortId.PlayablePath`; a news report under a news show is nested under its outlet, `/news/{outlet}/{show}/{shortId}` via `CatalogueShortId.NewsShowReportPath`, #1652). They are omitted when null, so other episode responses keep their shape. A news report whose release is only a year also carries `releaseYearOnly: true` (#2024; `release` is then 1 January of that year). A film has no parent fields. The public GET is 404 for a removed item or parent. News, TV and film PATCHes re-index and, on removal, delete the search document and short link through `CataloguePlayableSearchSync`.

**Episode publish resolve by route.** Guid-only `POST episode/publish/{id}` keeps podcast-then-catalogue: `PodcastEpisodeResolver` first, then `ICataloguePlayableResolver.Resolve(id)` (three-container) when no podcast episode exists. Kind routes `POST film|newsreport|tvshowepisode/{id}/publish` set `EpisodePublishRequestWrapper.ExpectedKind`, **skip** `IPodcastEpisodeResolver`, and call `ICataloguePlayableResolver.Resolve(id, expectedKind)` (single container). A missing row, kind mismatch, or parent-removed catalogue playable returns `EpisodePublishStatus.NotFound` → HTTP 404 (not `Failed`/500).

**Naming rule:** never put a type named `Person`, `Podcast`, `Subject`, or bare `Episode` in `Api.Dtos` or `Api.Models` — those collide with `RedditPodcastPoster.Models.*` and break aliases. Use `PersonDto` / `PersonChangeRequest` (and likewise for Podcast/Subject).

**DTO naming (exemplary):**
- Top-level JSON entity roots → `*Dto` (`EpisodeDto`, `PublicEpisodeDto`, `IndexerStateDto`).
- Top-level verb/outcome envelopes → `*Response` (`EpisodeUpdateResponse`, `IndexPodcastResponse`).
- Nested members of a single root → inner types **without** a `Dto` suffix (`DiscoveryResponse.Item`, `IndexPodcastResponse.IndexedEpisode`, `EpisodeDto.PersonMatch`, `SubmitUrlResponse.ItemState`).
- Shared nested enums used by several roots → sibling file, no `Dto` suffix (`SearchIndexerState`).
- Prefer flat projections over inheriting domain entities (especially `Episode`).
- Never put `Dto` on a type that is only nested under another JSON root.

**Rename and other split bodies:** wire JSON is an `Api.Dtos` request. The controller maps it to an `Api.Models` command or change request. `PodcastRenameRequest` becomes `PodcastRenameCommand`. A `[FromBody]` change request becomes the same-named type in `Api.Models` via `ToModel()`.

---

## Layer rules (checklist)

### Controllers

- [ ] Import only the handler area(s) you call (`using Api.Handlers.People;` — not every area).
- [ ] Do not import a non-existent `Api.Handlers` namespace (types live in nested areas).
- [ ] Deserialize mutations to **Dtos** request types and map them to **Models** before the handler.
- [ ] Pass thin wrappers (`*RequestWrapper`) into handlers when route ids + body must travel together.

### Handlers

- [ ] Depend on `I{Area}{Verb}Service` (or equivalent), not repositories directly (unless a rare pure map with no I/O).
- [ ] Signature: `Handle(IHandlerContext ctx, …, CancellationToken ct)` — never `HttpRequestData` / `ClientPrincipal`.
- [ ] Exhaustive `switch` on status; unexpected → log + `ctx.InternalError(ApiErrorResponse.Failure(...), ct)`.
- [ ] Queries: `using Api.Dtos.Extensions;` and `.ToDto()` into `ctx.Ok` only.
- [ ] Commands: `ctx.Accepted()` with no body, or a command-outcome type. Never `entity.ToDto()` on a write.
- [ ] Use `ctx.Subject` / `ctx.Query(...)` only when needed (most handlers ignore subject; auth already ran).
- [ ] Keep orchestration light; query parsing and batch mapping belong in services / `Dtos/Mapping` (handlers stay status→HTTP).

### Services / appliers

- [ ] **No** `using Api.Dtos` (or Dto types) in `Services/`.
- [ ] Accept `*ChangeRequest` / commands / wrappers from Models; apply onto domain entities (`PersonChangeApplier`, `PodcastChangeApplier`, `SubjectChangeApplier`, `EpisodeChangeApplier`).
- [ ] Return `*Result` / `*Outcome` records with a status enum.

### Dtos / mapping

- [ ] Prefer `Dtos/Extensions/*Extension.cs` for `ToDto`.
- [ ] Use `Dtos/Mapping/` when mapping needs DI (e.g. `EpisodeDtoMapper`).
- [ ] Keep `[JsonPropertyName]` stable when renaming CLR types (`Person` → `PersonDto`).

---

## Podcast kind transfer (background job)

`POST podcast/{id}/kind` **enqueues** a transfer (Storage Queue `podcast-kind-transfer`) and returns **202** with a command-outcome body (`status: Queued`, `statusPath`). It does **not** wait for the move. A queue-triggered function runs `PodcastKindTransferService` (single-flight LookUps lock unchanged). `GET podcast/{id}/kind` is the query: Queued / Running / Completed / Failed / Incomplete / Idle / NotFound from the job document, lock, and parent presence. Job phase `Running` without a fresh single-flight marker is surfaced as **Failed** (dead worker), never authoritative Running.

**Job lifetime and container (#1665).** The `ParentKindTransferJob` document is a status record, not a durable lookup, so it lives in its own Cosmos container `ParentKindTransferJobs` (partition `/id`, `defaultTtl: -1`; setting `cosmosdb__ParentKindTransferJobsContainer`, see `Infrastructure/cosmos-db.bicep` / `functions.bicep`), not in LookUps. It carries a Cosmos `ttl` of 7 days (`TimeToLiveSeconds`, `ParentKindTransferJob.DefaultTimeToLiveSeconds`) that `ParentKindTransferJobStore.Save` sets on every write, so each phase transition (Queued, Running, terminal) restarts the clock. The single-flight lock marker (`ParentKindTransferLock`) stays in LookUps. Readers treat a missing job as no job: `GET` falls back to the podcast / same-id TV show / news organisation derivation (podcast still present is `Idle`, a same-id TV show or news organisation is `Completed`, otherwise `NotFound`); enqueue proceeds as if nothing is queued; a late worker result or `MarkRunning` upserts a fresh job. The container is ephemeral operational state and is not backed up by `CosmosDbDownloader` (like `EpisodeLookupMisses`). Job documents that earlier builds wrote to LookUps (no `ttl`) are orphaned: nothing reads them, they are harmless dead rows, and deleting them is a separate data operation that needs explicit approval. A transfer that is Running across the deploy is still protected by the unchanged LookUps lock marker; its job reads as absent until the worker writes its next phase.

### Release train (do not deploy ahead of website)

This POST contract is **breaking** for the live curator UI: the website still binds the old sync body (`transferInProgress` / `retryRequired` / `playableCount`). Merge to `main` ships `api-infra` via `deploy.yml`. **Do not merge or deploy this Function change until the website polling PR is ready to ship in the same release train** (or hold Actions / use an interim dual-read). Api Worker proxy alone is not enough — the Angular client must poll `GET …/kind` after `202 Queued`. Companion Worker: Api `#212`.

### Operators: queue host settings

`Cloud/Api/host.json` sets `extensions.queues` for this workload: `visibilityTimeout` 5 minutes (host renews while the invocation runs; transfers heartbeat about once a minute), `maxDequeueCount` 3, `batchSize` 1. The enqueue path still calls `CreateIfNotExistsAsync` (UAMI needs Storage Queue Data Contributor). Manual `QueueClient` uses the connection string locally and identity-based `AzureWebJobsStorage__accountName` / `__clientId` in production (same split settings as the `[QueueTrigger]` binding).

---

## Adding a new endpoint

1. **Decide the area** (or add `Handlers/NewArea` + `Services/NewArea` with matching namespaces).
2. **Models** — command or change request the service applies (`*ChangeRequest` / `*Command`); `*Result` + status enum for the service return. The `[FromBody]` type is the matching `Dtos` request, mapped in the controller.
3. **Service** — `IFooService` + `FooService` as separate files in `Services/{Area}/`; register via `AddApi{Area}()` in `Extensions/ApiAreaServiceCollectionExtensions.cs` (wired from `Ioc.cs`).
4. **Handler** — `IFooHandler` + `FooHandler` in `Handlers/{Area}/`. Queries map status to `ctx.Ok(entity.ToDto())`. Commands map status to `ctx.Accepted()` with no body, or a command-outcome body. Failures use `ApiErrorResponse`. Never the saved aggregate.
5. **Dto** (if new response shape) — `Dtos/FooDto.cs` + `ToDto` extension in `Dtos/Extensions/` (no static factories on DTO types).
6. **Controller** — one method under `Controllers/` (`Api.Controllers`): roles + `HandleRequest(..., handler.Handle, ...)`.
7. **Tests** — at least: service status cases and/or handler status→HTTP matrix (see below).

---

## Auth and hosting

| Concern | Where |
| ------- | ----- |
| Role gates | `BaseHttpFunction.HandleRequest` — roles passed per action (`curate`, `admin`, `publish`, …) |
| Public-but-authenticated | `HandlePublicRequest` (e.g. public episode) — principal required, no curate role |
| Queries MCP may read | `HandleMcpReadRequest` (elimination-terms and title-casing GETs for `admin`; news show, film and TV show GETs for `curate`; never a command) — the route's role or `read:mcp` on an Api-audience token, `use:mcp` and `admin` on an MCP-resource token |
| Supervised discovery over MCP (#2224) | `HandleSupervisedDiscoveryRequest`, on `SupervisedDiscoveryHttpFunction`, the base of the two discovery controllers and `EpisodeController` only (`GET` / `POST DiscoveryCuration`, `GET DiscoverySubmissions`, `GET DiscoverySubmissions/{id}` and `GET episode/{podcast}/{episodeId}` only; the episode read answers `EpisodeEditFieldsDto` alone) — an MCP-resource token needs `use:mcp`, `curate` and `curate:supervised` and neither `supervise` nor `admin`; other callers as `HandleRequest` |
| Proposal apply (cultpodcasts/Api#603) | `ProposalController` (`POST proposal/{id}/apply`) — `supervise` or `admin`, checked again on the token itself and against the claimed proposal read from the api Worker; see `docs/proposal-apply.md` |
| Caller principal | `IClientPrincipalFactory` — Auth0 bearer token. `hosting:UseAppServiceAuthentication` (default off) is only for use with App Service Authentication enabled |
| Memory probe | `MemoryProbedHttpBaseClass` + `IMemoryProbeOrchestrator` |
| DI | `Ioc.cs` — domain `Add*` extensions, then `AddApiEpisodes()` / `AddApiPeople()` / … area helpers |

Production deploy is by **script** (blob + restart), not inferred from CI — see repo deploy-truth rules / `docs/deployment.md`.

---

## Testing

Tests live under `Cloud/Unit-Tests/FunctionHost.Tests/Api/`:

| Focus | Example |
| ----- | ------- |
| Handler status → HTTP | `Handlers/HandlerStatusMatrixTests.cs`, `Handlers/ThinHandlerTests.cs` |
| Service results | `Services/*Tests.cs`, `EpisodeDeleteServiceTests.cs` |
| Pure appliers | `EpisodeChangeApplierTests.cs` (in-memory entity, no Cosmos) |
| Controller auth | `Controllers/PublicControllerAuthTests.cs`, `EpisodeControllerAuthTests.cs` |
| DI smoke | `ApiIocTests.cs` — resolves handler entry points |

```powershell
dotnet test Cloud/Unit-Tests/FunctionHost.Tests/FunctionHost.Tests.csproj --filter "FullyQualifiedName~Api"
```

Prefer mocking `IMemoryProbeOrchestrator.Start` → `IMemoryProbeScope` when exercising memory-probed controllers.

**Do not** write production Cosmos episode documents from tests or agents without explicit approval (see episode guest-handles guardrail).

---

## Anti-patterns

| Avoid | Prefer |
| ----- | ------ |
| Fat multi-verb handler | One handler + one service per verb |
| `HttpResponseData` in `Services/` | Return `*Result`; handler maps HTTP |
| `HttpRequestData` / `ClientPrincipal` on handlers | `IHandlerContext` (+ separate `CancellationToken`) |
| `CancellationToken` on `IHandlerContext` | Keep CT as a `Handle` parameter; pass into `ctx.Ok(body, ct)` |
| `new PersonDto { ... }` inside a service | Return a status result; a query handler `.ToDto()` |
| Command returns the resource `*Dto` (`ctx.Accepted(entity.ToDto())`) | `ctx.Accepted()`; client GETs the resource |
| Command result carries the saved aggregate | Status and command details only |
| Inheriting domain `Episode` for API JSON | Flat `EpisodeDto` projection |
| Top-level entity DTO without `*Dto` suffix | `PublicEpisodeDto`, `IndexerStateDto`, … |
| Shared nested type forced inner on one root | Sibling file when several roots use it |
| `SubmitUrlResponse.Failure` for unrelated APIs | `ApiErrorResponse.Failure` |
| `Api.Dtos.Person` / bare `Person` as both GET and PATCH type | `PersonDto` + `PersonChangeRequest` |
| `using Api.Handlers;` + every area on every controller | Only the areas you use |
| Putting response types in `Api.Models` with domain names | Causes namespace shadowing; keep responses in `Dtos` with `*Dto` suffix |
| Inferring prod deploy/runtime from CI or traces alone | Deploy blob + `AppRequests` (repo guardrails) |

---

## Key source files

| Area | Path |
| ---- | ---- |
| Composition | `Ioc.cs`, `Extensions/ApiAreaServiceCollectionExtensions.cs` |
| Controllers | `Controllers/*Controller.cs` (`Api.Controllers`) |
| Auth base | `BaseHttpFunction.cs`, `MemoryProbedHttpBaseClass.cs` |
| Handler HTTP edge | `Handlers/IHandlerContext.cs`, `Handlers/HandlerContext.cs` |
| Person GET exemplar | `Handlers/People/GetPersonHandler.cs`, `Services/People/PersonGetService.cs` |
| Person mutate | `Models/PersonChangeRequest.cs`, `Services/People/PersonChangeApplier.cs` |
| Episode mutate | `Models/EpisodeChangeRequest.cs`, `Services/Episodes/EpisodeChangeApplier.cs` |
| Response mapping | `Dtos/Extensions/PersonExtension.cs`, `Dtos/Mapping/EpisodeDtoMapper.cs` |
| Errors | `Dtos/ApiErrorResponse.cs` |
| Staged submissions | `Controllers/StagedSubmissionsController.cs`, `Dtos/StagedSubmissionDto.cs`, `Dtos/StagedSubmissionCommands.cs` |
| HTTP JSON helper | `Extensions/ResponseExtensions.cs` |

---

## Podcast backlog confirm (background job, #1668)

`POST podcast/index/{name}/backlog` **accepts** (HTTP 202, `IndexPodcastBacklogAcceptedResponse` with `jobId` and `statusPath`) and a queue-triggered function (`podcast-backlog-confirm`) works through the preview's episodes in batches, persisting progress to the `BacklogConfirmJobs` container (per-item 7-day `ttl`). `GET podcast/index/{name}/backlog/status` is the query (`IndexPodcastBacklogJobStatusResponse`). The 409 `previewExpired` / `indexingInProgress`, 404 and 400 answers are kept at accept time. It always answers 202 whatever the size of the backlog; a `Prefer` header is ignored. This is a breaking POST contract: see [docs/backlog-confirm-job.md](../../docs/backlog-confirm-job.md) for the design, convergence rules and deploy order (RPP -> Api -> website).
