# Cult Podcasts / RedditPodcastPoster — agent notes

## Auth0 permissions (api-infra)

Azure `HandleRequest` checks JWT **`permissions`** / OAuth **`scope`** via `ClientPrincipal.HasScope` — not ID-token roles. Submit URL: `["curate", "submit"]` on `SubmitUrlController`.

- **MCP read routes** (cultpodcasts/Api#455): `GET elimination-terms` and `GET title-casing-rules/{language}` use `HandleMcpReadRequest`. They take an Api-audience token with `admin` or `read:mcp`, or a token for the MCP resource (`<api audience>/mcp`) with `use:mcp` **and** `admin`. One exception (#2224): a supervised curator's MCP-audience token (`use:mcp`, `curate` and `curate:supervised`, without `supervise` or `admin`) may read the Discovery room and its own submissions, and submit a curation held for a supervisor (`GET`/`POST DiscoveryCuration`, `GET DiscoverySubmissions` and `GET DiscoverySubmissions/{id}`, via `HandleSupervisedDiscoveryRequest`). Every other route accepts the Api audience alone, and no MCP token drives any other command.
- **Applying an approved edit proposal** (cultpodcasts/Api#603): `POST proposal/{id}/apply` takes an Api-audience token of a person holding `supervise` or `admin` (not `curate:supervised`; `hosting:UserRoles` does not count; `curate` not needed). The id is all the caller sends: the proposal is read from the api Worker with the managed identity (Entra app role `Proposals.Read`, no Auth0 fallback). See [docs/proposal-apply.md](docs/proposal-apply.md).
- Cross-repo map: [`website/cultpodcasts/docs/auth0-roles-and-permissions.md`](../../website/cultpodcasts/docs/auth0-roles-and-permissions.md)
- Discovery curation: [`docs/discovery-curation-api.md`](docs/discovery-curation-api.md)
- Weekly hubs-only sitemap (R2 publisher, served by the website): [`docs/sitemap.md`](docs/sitemap.md)
- **Planned epic (not scheduled):** [`docs/catalogue-content-types-epic.md`](docs/catalogue-content-types-epic.md) — separate TvShow/TvShowEpisode, **Film** (made-as-film one-off, cinema or TV; no parent), NewsOrganisation/NewsReport containers + unified search `contentKind` (`Episode | TvShowEpisode | Film | NewsReport`). Phase 0 sign-off 2026-09-23: [ADRs](./docs/adr/README.md), [search storage impact](./docs/catalogue-content-types-search-storage-impact.md). Do not use product name Movie.
- **Search platform epic (in progress):** replace Azure AI Search Free with D1 FTS — start at [`docs/search-platform/README.md`](docs/search-platform/README.md) / [`agent-handoff.md`](docs/search-platform/agent-handoff.md) when an `SP-*` ticket is thin. Parent narrative: [`docs/search-platform-epic.md`](docs/search-platform-epic.md). Board label `epic:search-platform`; epic issue SP-E. No production api Worker `searchPrimaryEngine` azure -> d1 flip or Worker deploys unless explicitly asked.

## Provision latch (HARD)

After a failed Actions **provision** (`run_provision` / `Infrastructure/**` apply), repo variable `PROVISION_LATCH` blocks later **package-only** deploys until provision succeeds. Do **not** `bypass_provision_latch` or `gh variable delete PROVISION_LATCH` unless the user explicitly requests that break-glass in the current conversation. Prefer Run workflow with `run_provision=true`.

**Local Function deploys also circumvent the latch.** Do **not** run `scripts/deploy-*.ps1` or honour **deploy functions & clis** as a workaround for a latch-blocked / failed Actions package-only run unless the user explicitly asks for that break-glass **and** acknowledges infra may be incomplete (unapplied bicep). Prefer `run_provision=true` to clear the latch. Detail: [`docs/deployment.md`](docs/deployment.md) § Provision latch.

Authoritative: [`docs/deployment.md`](docs/deployment.md) § Provision latch · [`.cursor/rules/production-deploy-truth.mdc`](.cursor/rules/production-deploy-truth.mdc).

## FilmSearchPusher / FilmSearchPush - keep until search is on Cloudflare D1 (HARD)

Do **not** retire, delete or "clean up" the `FilmSearchPusher` console (+ Tests), the `FilmSearchPush` library in `RedditPodcastPoster.EntitySearchIndexer`, `IFilmSearchPushWatermarkStore` / `FilmSearchPushWatermark` or `ModelType.FilmSearchPushWatermark` until search moves off Azure AI Search to Cloudflare D1 and films are indexed there (interim: schedule the film push, #1408). The Azure AI Search tier's data sources (3 on Free) are all used by episodes, TV and news, so films have no pull indexer, and this is the only bulk path that gets films into search (for example after an index rebuild). Jon, 12 Nov 2026 (#1369 / PR #1405). Rule: [`.cursor/rules/film-search-pusher-keep.mdc`](.cursor/rules/film-search-pusher-keep.mdc).

## Unit tests (HARD)

Any agent (Cursor, Codex, Copilot, etc.) editing tests **MUST** follow:

- [`.cursor/rules/unit-tests-enforcement.mdc`](.cursor/rules/unit-tests-enforcement.mdc) (always-on summary)
- [`.cursor/rules/unit-tests.mdc`](.cursor/rules/unit-tests.mdc) (full contract)

Mechanical check (local + CI):

```powershell
pwsh ./scripts/assert-unit-test-guardrails.ps1 -GitChanged
# or against main:
pwsh ./scripts/assert-unit-test-guardrails.ps1 -GitChanged -BaseRef origin/main
```

Cursor also runs this via `.cursor/hooks.json` on `stop` / `afterFileEdit`.

## Streaming submit orchestration (contracts)

Cross-repo streaming ingest contract (membership `service`, prepare/submit): [`docs/streaming-submit-orchestration.md`](docs/streaming-submit-orchestration.md). JSON copy under `docs/contracts/` must match Api fixture — `pwsh ./scripts/assert-streaming-submit-contract-copy.ps1`.

## TypeScript API contracts

HTTP DTO TypeScript, JSON Schema and Zod are generated from `[ExportContract]` types during the build of `Tools/ContractExporter` into gitignored `contracts/src`, `contracts/schemas` and `contracts/typecheck`. CI typechecks that output. `contracts/package.json` stores the release line (`major.minor.0`). The publish workflow assigns the patch and publishes only when a hash of the generated files differs from the latest GitHub Packages version. Install notes: [`docs/typescript-contracts.md`](docs/typescript-contracts.md).

## Public metadata comes from search (HARD)

Film, TV show and news details, links included, reach public pages through search. If search does not have them yet, the feature waits. Do not build another file or web address for them. What already exists stays.

## CQRS (HARD)

A command changes state and returns an acknowledgement (empty 202) or a command outcome. It does not return the resource read model. A query returns the read model and changes nothing.

After an acknowledgement, the client GETs the resource and binds that body. A write that returns the resource, or a query that changes state, is a CQRS breach. A command result carries status and command details, not the saved aggregate.

Authoritative: [`Cloud/Api/architecture.md`](Cloud/Api/architecture.md) § CQRS.

## Episode language (HARD)

`Episode.Language` **null = English**. Never read-time coalesce to `Podcast.Language`.

Podcast API default-language changes must use `ApplyPodcastDefaultLanguageChange(previous, new)` —
update only episodes that still follow the **previous** default. Do **not** use
`inheritLanguageIfUnset: true` for that path (it treats English null as unset).

Authoritative: [docs/episode-language.md](docs/episode-language.md) ·
[`EpisodeLanguageResolution`](Class-Libraries/RedditPodcastPoster.Models/Episodes/EpisodeLanguageResolution.cs).

## Catalogue & playlist pagination (HARD for related changes)

Before changing Spotify paginators, YouTube playlist walks, expensive-query flags,
`PlaylistOrder`, or `SkipExpensive*` gates, read:

- [docs/catalogue-pagination.md](docs/catalogue-pagination.md) — Spotify + YouTube + Apple cold-start design, caps, flag lifecycle, test matrix
- [Class-Libraries/RedditPodcastPoster.EpisodeLookup/README.md](Class-Libraries/RedditPodcastPoster.EpisodeLookup/README.md) — **clearing-house for every Spotify/Apple single-episode lookup** (index, submit, discovery, enrich). Any change must consider every use case and start with a business-rules test.
- [docs/youtube-playlist-order.md](docs/youtube-playlist-order.md) — YouTube Arbitrary / curated depth

Keep circuit-breaker and flag-flip **log message prefixes** stable (App Insights keys off them).
Every behaviour change in those areas **MUST** ship with a `BusinessRules/**` test whose
`DisplayName` states the rule.

## Domain conventions

- Moving or attaching an episode never deletes its social-post state: the posted / tweeted / Bluesky flags and post ids go with the item, in the same write (`PostStateCarry.Carry`; trailers store `postState`). A new attach/merge route that deletes an episode row must call it (Jon, 18 Dec 2026; #1898); see [docs/youtube-alternates.md](docs/youtube-alternates.md#social-post-state-goes-with-the-item-1898).
- A TV show is never parented by a news organisation; a show that belongs to one is a NewsShow (Jon, 12 Dec 2026).
- A parent's title regex (podcast `TitleRegex`, or a news organisation's / TV show's `indexing.titleRegex` on a post projection) is only compiled via `Podcast.CreateTitleRegex` (`Podcast.TitleFlags`, case-insensitive) — display DTOs, homepage and social posts alike (#1378).
- Social posting eligibility: a podcast episode is postable to X/Bluesky only with a YouTube or Spotify URL (YouTube only for a YouTube release-authority podcast); a catalogue playable (TV episode, news report, film) is postable with **any** watch/listen URL (YouTube only when its parent is YouTube release-authority, same as podcasts), so a streaming-only item is posted (#1674). The two use different `IPodcastEpisodeFilter` methods (`...CataloguePlayables`), so do not route one through the other. See [docs/catalogue-social-posting.md](docs/catalogue-social-posting.md).
- Twitter/Bluesky handle fields are normalised and validated only by `SocialHandle` on every write route; posters do not normalise at read time. See [docs/social-handles.md](docs/social-handles.md) (#1897).
- Podcast `DescriptionRegex` is only compiled via `DescriptionRegexTokens.Create` (tokens `{episode-title}`, `{podcast-name}`, 2s match timeout); see [docs/description-regex-tokens.md](docs/description-regex-tokens.md).
- YouTube episode images are chosen only by `YouTubeThumbnailResolver` (success status + taller than the 90px placeholder) and are never cleared; recent `maxresdefault`/`hq720` images are re-checked hourly by the Indexer `YouTubeThumbnailRecheck` activity. See [docs/youtube-thumbnails.md](docs/youtube-thumbnails.md).
- Search documents store compact service identifiers and short key names. The UI reconstructs URLs. Call the type `CompactSearchRecord`. Do not add `V2` or `Legacy` names.
- Do not add Episode members for compact IDs. Use the existing Spotify, YouTube, and Apple IDs. Derive the Apple episode slug from the Apple URL.
- A title carrying the 📱 mobile-version indicator is never indexed, hidden from the discovery list, and refused on the submit / staged-commit create path (`MobileVersionTitle.IsMobileVersion`, title rule only: no exception list, probe or aspect check; stored episodes untouched; Jon, 18 Dec 2026, #1892). See [docs/mobile-version-titles.md](docs/mobile-version-titles.md).
- Discovery identity holds (#1703): an ambiguous shared-channel YouTube video is recorded as a `DiscoveryIdentityHold` (dedicated `DiscoveryIdentityHolds` container, id = discovery result id, per-item `ttl` Open 30 days / finished 7 days, excluded from backups, DatabasePublisher, PublishR2 and search) instead of failing ingest with `AmbiguousPodcastNameException`; the curator resolves it with a chosen `podcastId` (`POST DiscoveryCuration/holds/{id}/resolve`) or dismisses it. See [docs/discovery-identity-holds.md](docs/discovery-identity-holds.md). Submit URL keeps its 409 candidates.
- Cosmos container name is `LookUps` (not `knownTerms`). `KnownTerms` and elimination terms are items in `LookUps`. File-key uniqueness lives in `FileKeyClaims` (not LookUps): uncommitted leases are short-lived; **committed** claims are permanent (`ttl: -1`) and the container grows with the catalogue (ADR [0005](docs/adr/0005-file-key-claims-committed-permanent.md) / #1307) — do not purge committed rows as “temp cleanup”. Infrastructure includes a `PushSubscriptions` container, an ephemeral `IndexPreviewHandoffs` TTL container (not `LookUps`) for backlog-index preview hand-offs (#1656), a `BacklogConfirmJobs` container (not `LookUps`; per-item 7-day `ttl`; kept out of backups, DatabasePublisher and search) for the durable backlog-confirm job that makes `POST podcast/index/{name}/backlog` a 202 (#1668, [docs/backlog-confirm-job.md](docs/backlog-confirm-job.md)), a `DiscoveryIdentityHolds` container (not `LookUps`; per-item `ttl`, Open 30 days / finished 7 days; kept out of backups, DatabasePublisher, PublishR2 and search; #1703), and a `ParentKindTransferJobs` container (not `LookUps`; per-item 7-day `ttl`) for podcast kind-transfer job status (#1665; the single-flight `ParentKindTransferLock` marker stays in `LookUps`). Staged submits (#1211) live in a `StagedSubmissions` container (`IStagedSubmissionRepository`, partition `/id`, per-item `ttl` set by the repository from the state: pending 14 days, committed/discarded 7 days). `cosmosdb:StagedSubmissionsContainer` defaults to `StagedSubmissions`. It is in CosmosDbDownloader backups but never in `cultpodcasts-ds`, DatabasePublisher or PublishR2. Atomic staging (#1698) claims each normalised URL in a short-lease `StagedSubmissionClaims` container (`IStagedSubmissionClaimStore`, per-item `ttl` 120s, released after staging) that is kept out of backups, DatabasePublisher and search. News podcasts (ADR 0008, #2285) live in a `NewsPodcasts` container (partition `/id`, no ttl, `cosmosdb:NewsPodcastsContainer` defaults to `NewsPodcasts`, in backups); one id is never in both `Podcasts` and `NewsPodcasts` except during a transfer, and only `IParentKindTransferWriter<T>` may write past that rule. CosmosDbDownloader backs up every durable container (`NewsShows`, `FileKeyClaims` all rows, `DiscoverySubmissions` included, #1765); a new `CosmosDbSettings` container must be added to `CosmosContainerBackupCatalogue` as downloadable or excluded with a reason (a business-rules test enforces it).
- Use detached `Podcast` / `Episode` models and the `PodcastEpisode` pair. Canonical repositories are the split-container implementations in `RedditPodcastPoster.Persistence`. Do not reintroduce `Persistence.Legacy` or embedded-container repositories.
- Committing a staged item attaches **every** stored URL (`normalisedUrls`), not only `SubmittedUrl`, with one outcome per URL (`commit.urls`: Attached, Conflict, NotMatched, Failed); a conflicting or failed URL never aborts the others or the commit. Jon, 12 Dec 2026 (#1686); see [docs/staged-submission-commit-urls.md](docs/staged-submission-commit-urls.md). Entry doc for the whole feature (routes, states, flag, rollback, pending companions): [docs/staged-submissions.md](docs/staged-submissions.md) · [ADR 0007](docs/adr/0007-staged-submissions-container-and-lifecycle.md).
- Episode ID is globally unique. Azure Search indexing does not use soft-delete.
- Date-times are UTC. An unspecified-kind `DateTime` is UTC (`UtcDateTimes.ToUtc`). Never convert `DateTime` to `DateTimeOffset` implicitly or with `new DateTimeOffset(dateTime)`: both read unspecified as host-local time (#1191, #1194). Use `UtcDateTimes.ToUtcOffset`. The API writes every date-time as ISO-8601 with `Z` (contract: `FunctionHost.Tests` `UtcJsonDtoContractRules`); the only exception is the discovery schedule's UK-local `slotStartUk`. Date-only releases stay at midnight UTC on that date. Cross-hop audit + test matrix: [`docs/utc-datetime-contract.md`](docs/utc-datetime-contract.md) (#1212).
- A news organisation may hold extra YouTube channels in its own `additionalYouTubeChannels` (`NewsOrganisation.AdditionalYouTubeChannels`, `[{ youTubeChannelId, youTubePlaylistId? }]`, news PATCH; each channel is channel-wide or scoped by its own playlist, and the main playlist scopes only the main channel). Podcasts have the same shape on `Podcast.AdditionalYouTubeChannels` (#1615, podcast PATCH). It is not on the shared `CatalogueIndexingSource` and TV shows have no such field: do not add parent-specific fields to the shared indexing block. Any owner lookup or uniqueness check on a YouTube channel must match a news organisation's **or** podcast's main **or** additional channels (a TV show's main channel only), and any playlist-scope decision must use `CatalogueParentYouTubeChannels.Of(parent).PlaylistIdOn(channelId)`, never the main `YouTubePlaylistId` alone. See [docs/news-organisation-multiple-youtube-channels.md](docs/news-organisation-multiple-youtube-channels.md) (#1370 / #1615).
- `podcast.Removed` is the removal flag. Do not trust episode-level `podcastRemoved` when deciding whether an episode can be posted.
- Container factories are explicit: `CreatePodcastsContainer()` and `CreateEpisodesContainer()`.
- Cosmos settings bind to the `cosmosdb` configuration section.
- `docs/migration` is historical. When persistence architecture changes, update `docs/migration/README.md` and `docs/post-migration/README.md`. Keep `docs/post-migration/cost-analysis.md` current and name the next step.
- Do not change Reddit posting or Twitter posting while doing cost-reduction work unless that change is requested.
- Indexer cost investigation must cover every activity in the orchestration, not only Indexer. Cost-probe logs are Warning or above. For the Indexer cost probe, log `updateMs` only.
- Before judging an Azure Search indexer rerun, wait until the newly triggered run has started.
- In duplicate-episode verification, do not modify backup files. A canonical episode must not be ignored or removed when any deleted duplicate had ignored or removed set to false.
- Azure Functions Flex Consumption `instanceMemoryMB` is 512, 2048, or 4096.
- Memory probing goes through `IMemoryProbeOrchestrator`: `Start(nameof(Class))` and `End()`. `MemoryProbeOptions` decides whether a session is created.

## Review gate (HARD, cultpodcasts/RedditPodcastPoster#1507 / #1563)

`.github/workflows/review-gate.yml` publishes the commit status **`review-gate`** on every PR head SHA. It is red until the review-implement-pr reviewer says the **current head commit** is acceptable **in visible review text**, so a PR cannot be merged mid-review or on a stamp alone. It does **not** look at CI: CI must be green separately. When the status is failure the Actions job also fails so the check run matches.

**Visible verdict rule (Jon, Dec 2026; PR #1746 went green on a hidden marker with no review):** a head is acceptable only when a trusted account (OWNER, MEMBER or COLLABORATOR) has posted a PR **issue comment** or a **PR review** whose body, as rendered, says plainly

`Acceptable to merge on head <full 40-char head sha>`

**on its own line** (a markdown heading, list or emphasis prefix and a trailing full stop are fine; a sentence around it, such as "NOT acceptable to merge on head ...", is not a verdict), together with substantive review text (at least 200 characters and 25 distinct words of 3+ letters besides that line: what was reviewed, findings and their outcome; entities are decoded and URLs ignored). HTML comments (an unclosed `<!--` hides the rest of the body), link-reference definitions, quoted lines, code, image syntax and link destinations are not rendered text and are ignored. The gate **fails closed** on raw HTML beyond a small allow-list (no attributes except `href` on `<a>` and `open` on `<details>`; so no `hidden`, `aria-hidden`, `style`, `<style>`, `<textarea>`, `<template>`, unclosed tags): such a body has no verdict and the status says to post plain markdown. Put any other `<...>` text (generics like `Task<T>`, placeholders like `<n>`) in backticks, or it trips the same rule. The hidden marker `<!-- review-gate: acceptable sha=<head sha> -->` and an Approve with no such text **never** turn the gate green: the status stays red and its description says what is missing. Withdraw with **Request changes**, visible text `Changes requested on head <sha>`, or the hidden `<!-- review-gate: changes-requested sha=<head sha> -->` marker (withdrawing may stay hidden; it fails safe).

The reviewer's **final step** when its verdict is acceptable:

1. Check that every other check for the head SHA has passed (`gh pr checks <n>`). Never mark a SHA while CI is pending or red.
2. Post the **visible verdict** as a PR issue comment (`gh pr comment <n>`) or as the body of an **Approve** review on the current head. It must contain the line `Acceptable to merge on head <head sha>` (full SHA from `gh pr view <n> --json headRefOid --jq .headRefOid`, as plain text on its own line, not in backticks or a quote) and the review summary in plain markdown (no hidden HTML, no unclosed `<!--`). Also add the hidden marker `<!-- review-gate: acceptable sha=<head sha> -->` to the same body if you want the legacy trail; it is optional and never sufficient.
3. A visible verdict in an Approve review auto-adds `review-acceptable`. For a comment, **then** add the label: `gh pr edit <n> --add-label review-acceptable` (a label with no acceptable verdict for the head SHA and no carried acceptance is removed).
4. Check `review-gate` is green (`gh pr checks <n>`), then move the card to Ready For Review.

Rules:

- Only the reviewer posts the verdict and adds the label. The implementor never does.
- Verdicts count only from OWNER, MEMBER or COLLABORATOR accounts, only for the exact head SHA named in the text, and only from non-quoted, non-code text. Verdicts are ordered by when the comment or review was created, so editing an old comment does not make it the latest; the latest verdict per head SHA wins; inside one body changes-requested beats acceptable. A dismissed review is ignored. Once the gate script change merges, open PRs that were cleared by a hidden marker or a bare Approve need the visible comment re-posted once.
- Any new push removes `review-acceptable` and turns the status red, **except** a head that is only merge-from-base commits on top of a SHA the reviewer already marked acceptable (visibly): `.github/scripts/merge-only-tip.cjs` walks first parents (max 10 hops) and the acceptance and label **carry** with no re-mark (cultpodcasts/RedditPodcastPoster#1555). Each hop must be a two-parent merge whose second parent is on the base branch, whose merge delta is a subset of the base side, and whose tip matches the base on every base-touched path, verified from complete compare file listings (GitHub returns at most 300 files per compare and does not page them, so a listing that reaches 300 fails closed). Filename overlap with the base is allowed when those checks hold (stacked / cherry-pick tips). Rebases, feature commits, evil or divergent merges, a changes-requested verdict on the way, or an API error do not carry: the reviewer re-checks and posts a new visible verdict as before.
- The workflow runs on `pull_request_target`, `issue_comment`, and `pull_request_review`, always checking out the **default branch** only (`persist-credentials: false`), so editing the gate in a PR does not change that PR's result.
- **Process interlock, not a security boundary.** The reviewer, the implementor and Jon all post as `cultpodcasts` (author association OWNER), and anyone with write access can label or post a status. "Only the reviewer posts the verdict" is enforced by agent rules, not by GitHub. (Possible future hardening: a separate reviewer GitHub App, with verdicts accepted only from its bot login.)
- The job is named `publish-status`, not `review-gate`, so the only thing called `review-gate` is the commit status. GitHub would otherwise require a check run and a status of the same name.
- Follow-on after merge (needs Jon's OK): require `review-gate` on `main`, with its source pinned to **GitHub Actions** (the app that posts the status), not "any source".

### When Claude takes part in a review (cultpodcasts/RedditPodcastPoster#2158)

A Claude review run posts two visible comment lines, each on its own line, with the same trust and rendering rules as the verdict:

- `Claude review started on head <full 40-char sha>` before its reviewers start.
- `Claude review complete on head <full 40-char sha>` once its findings are posted as review threads.

After a start the gate is red until a later completion, and then until the acceptable verdict that counts is no older than that completion. Without these lines the gate behaves as before, so reviews without Claude are unaffected. To release an abandoned run, post the completion line saying it was abandoned, then a fresh verdict. `/ship` and a hand-run `/code-review` do not post these lines; their inline comments are still covered by the review thread rule.

## Linking PRs to tickets (HARD)

- Every PR for a ticket links it with a **closing keyword** so it shows under the issue's **Development** panel: same repo `Closes #N`; another repo `Closes cultpodcasts/<repo>#N` (e.g. Api / website companions of an RPP ticket: `Closes cultpodcasts/RedditPodcastPoster#N`). Do **not** use `Refs` for the ticket a PR delivers — `Refs` PRs are invisible under Development.
- A ticket with PRs in several repos stays **open until ALL of its PRs are merged**. GitHub closes it on the first `Closes` merge; `.github/workflows/issue-close-sibling-guard.yml` (mirrored in RedditPodcastPoster, Api and website) reopens it while any PR for it is still open (Development links, cross-references incl. `Refs`, trio search) and restores the board card to In Progress (cultpodcasts/RedditPodcastPoster#1423).
- List companion PRs in the PR body (`Companions: cultpodcasts/Api#…, cultpodcasts/website#…`) with the merge order.

## Cursor Cloud specific instructions

Multi-repo workspace: this repo is at `/agent/repos/redditpodcastposter` alongside `/agent/repos/api`
and `/agent/repos/website`. Uses the **.NET 11 SDK** (installed at `~/.dotnet`; login shells get it
from `~/.bashrc`, else prepend `$HOME/.dotnet` and set `DOTNET_ROOT=$HOME/.dotnet`). `pwsh` is
available for the guardrail scripts.

- **HARD**: Never use the `pin-github-identity` skill (or `GH_TOKEN` process-override from `gh auth token --user …`) on Cursor Cloud / Cloud Agent VMs; GitHub identity is whatever Cursor assigned to the run.
- **Vendored Reddit.NET removed (unused)**: the old `Third-Party/sirkris-Reddit.NET-1.5.3` project is no
  longer used and its `RedditPodcastPoster.slnx` entry has been dropped. No repo code references
  `Reddit.NET` (there is no `using Reddit;`). Do **not** re-add a `Third-Party/**` project or a solution
  reference to it. (Historical note: it was a maintainer fork never committed to git, so any solution
  reference to it breaks `dotnet restore` on a clean checkout.)
- **`Discover.slnf`**: forward-slash paths only; every entry must exist in `RedditPodcastPoster.slnx`
  (`pwsh ./scripts/assert-slnf.ps1`). Prefer full-solution build/test unless you need the filter.
- **slnx membership**: every on-disk `*.csproj` under the repo root is in `RedditPodcastPoster.slnx`
  except the documented allowlist (generated `obj`/`bin`; local `.tmp*` scratch). The assert walks
  the filesystem (`Get-ChildItem`), not `git ls-files`. CI runs `assert-slnx-membership.ps1`.
- **Build / test** (matches CI, no cloud services needed — unit tests are fully mocked):
  `dotnet build RedditPodcastPoster.slnx -c Release` then
  `dotnet test RedditPodcastPoster.slnx -c Release --no-build` (~1762 tests). The startup update script
  pre-runs `dotnet restore` when the vendored project exists.
- **Running the Functions** (`func start` in `Cloud/Api|Discovery|Indexer`) additionally needs Azure
  Functions Core Tools + Azurite + Cosmos DB + Auth0 + provider secrets — none are provisioned in the
  local snapshot, so default to build + unit tests for local verification.