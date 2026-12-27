# Discovery identity holds: hold an ambiguous shared-channel video for a curator choice (#1703)

Parents: #1635 (Submit URL 409 candidates, Option A), #1839 (discovery runbook). Structure follows the backlog-confirm job ([backlog-confirm-job.md](backlog-confirm-job.md)). This is the RPP backend slice; the website picker and the Api Worker routes are companions (see [Companions](#companions)).

## Problem

A YouTube channel can be shared by several playlist-scoped podcasts. When none of their playlists contain a discovered video, `PodcastService.MatchYouTubeChannelOwner` cannot choose an owner and throws `AmbiguousPodcastNameException` (candidate podcast ids). Submit URL turns that into a structured 409 with the candidates (#1635). Discovery ingest used to catch it with the generic per-item handler, so the item became `AcceptError` with a raw exception text and the curator could miss that a decision was needed.

## Design (decision: hold + pick, Jon option A)

| Step | Who | What |
| --- | --- | --- |
| Hold | `DiscoveryCurationSubmitService.IngestResults` (Save, supervisor apply, retry) | On `AmbiguousPodcastNameException` for a result, `IDiscoveryIdentityHoldRecorder` records an **Open** hold (candidates, video, discovery report) and the item outcome is `IdentityHoldOpen` (not `Error`). The item is stamped `AcceptError` on the report as for the existing identity decision hold, so it stays visible there and is never silently accepted. |
| Query | `GET DiscoveryCuration/holds` | Open holds oldest first and `count` (the Discovery tab badge). Changes nothing. |
| Resolve | `POST DiscoveryCuration/holds/{holdId}/resolve` `{ "podcastId" }` | Re-submits that one result from its (already Processed) report through `RetryItemsAsync` with `SelectedPodcastIds[resultId] = podcastId`, then closes the hold `Resolved`. 202 with no body. |
| Dismiss | `POST DiscoveryCuration/holds/{holdId}/dismiss` | Closes the hold `Dismissed` without ingesting. 202 with no body. |

CQRS: the commands return an acknowledgement (empty 202) and never the hold or the episode; the client GETs `DiscoveryCuration/holds` again (the hold has left the open list) and, for a resolved one, the episode through the usual podcast / episode reads.

### Which podcast the choice settles

`DiscoveryUrlSubmitter` routes each URL by owner. When that throws `AmbiguousPodcastNameException` **and** `SubmitOptions.PodcastId` is one of the exception's candidates, that podcast keeps the URL (loaded with `IPodcastRepository.GetPodcast`). A choice outside the candidates, or no choice, still throws. A choice never overrides an owner that was decided (a playlist hit, a parent, a channel-wide podcast). Submit URL (`UrlSubmitter`, which already honours `podcastId`) and its 409 are unchanged.

### Preselection

By the time a hold exists no candidate's playlist contains the video, so the playlist cannot be the signal. `DiscoveryIdentityHoldPreselection` selects a candidate only when exactly one fits, in this order:

1. exactly one candidate is among the discovery result's `matchingPodcastIds`;
2. else exactly one candidate has a non-empty `episodeIncludeTitleRegex` that matches the video title.

Otherwise `preselectedPodcastId` is omitted: a wrong default is worse than an explicit choice.

### Hold document and container

`DiscoveryIdentityHold` in the dedicated `DiscoveryIdentityHolds` container (partition `/id`, `defaultTtl: -1`, setting `cosmosdb__DiscoveryIdentityHoldsContainer`, defaults to `DiscoveryIdentityHolds` so code can ship before the setting). Id = the **discovery result id**: one hold per result, so recording again (a retry, a re-run) refreshes the Open hold and keeps `createdUtc`, and never creates a second. Fields: `discoveryResultsDocumentId`, `state` (`Open | Resolved | Dismissed`), `candidates [{ podcastId, name }]` (name snapshot for the picker), `preselectedPodcastId`, `videoId`, `videoUrl`, `title`, `thumbnailUrl`, `channelId`, `channelTitle`, `createdUtc`, `closedUtc`, `resolvedPodcastId`, `ttl`.

**TTL policy (decided here):** the store sets item `ttl` on every write from the state: **Open 30 days** (a curator window; each write restarts it), **Resolved / Dismissed 7 days** (idempotent replays and UI reconcile). An Open hold that expires is simply gone: the result stays `AcceptError` on its processed report and the next discovery run can find the video again. The container is operational curator state: excluded from `CosmosDbDownloader` (reason in `CosmosContainerBackupCatalogue`, enforced by its business-rules test), never in DatabasePublisher, PublishR2, `cultpodcasts-ds` or search. All times are UTC.

### Convergence rules

- **Idempotent record.** Same result, same hold. An Open hold is refreshed; a Resolved or Dismissed hold is never reopened.
- **Close only after ingest.** Resolve closes the hold only when the re-submit returned the item without an error. A failed re-submit (ingest error, language decision needed, removed podcast, report not Processed) leaves the hold Open and the command fails (500, or 409 for a report that is not Processed), so the curator can retry.
- **Allow-list of success.** Resolve closes the hold only when the item's outcome is a created, enriched or already-exists state (`CreatedPodcastAndEpisode`, `CreatedEpisode`, `EnrichedPodcastAndEpisode`, `EnrichedPodcastAndCreatedEpisode`, `EpisodeAlreadyExists`, `EnrichedPodcast`, `EnrichedEpisode`). Anything else (`DifferentPodcasts`, `NoUrls`, a language or identity decision, an error) is a failure: the hold stays Open, the command is 500 with the reason, and the result is not stamped accepted.
- **Idempotent resolve.** A second resolve to the same podcast is accepted without ingesting; to a different podcast is 409. **No ETag guard (decision):** record, resolve and dismiss are read-then-upsert. A concurrent double click to the *same* podcast is harmless (ingest matches the stored episode, `EpisodeAlreadyExists`). Two curators resolving to *different* podcasts can both ingest, a dismiss racing a resolve can overwrite `Resolved` with `Dismissed`, and a record racing a resolve can reopen a closed hold. Accepted for a single-curator queue; an `IfMatchEtag` guard (409 on a lost race) is the follow-up if that changes.
- **Language decisions (known limitation).** The resolve re-submit carries no language decision, so a result whose video language is unsupported fails with `LanguageDecisionRequired`: the hold stays Open and the command is 500 with no way forward from this route. Follow-up proposed (not built): accept an optional language decision in the resolve body, or fall back to the Save flow.
- **Exclusive decisions.** Dismissed holds cannot be resolved (409), Resolved holds cannot be dismissed (409). Dismiss twice is accepted. A podcast that is not one of the candidates is 400; an unknown hold 404.

### Scopes (copied from the nearest discovery routes)

| Route | Scope | Copied from |
| --- | --- | --- |
| `GET DiscoveryCuration/holds` | `curate` | `GET DiscoveryCuration` |
| `POST .../holds/{id}/resolve` | `curate`; **403 for a caller who also holds `curate:supervised`** | `POST DiscoveryCuration/{resultId}/ban` and `submit-outcome` (`curate`). Resolve ingests, so a supervised curator (whose Save is held for a supervisor) must not bypass that review here. |
| `POST .../holds/{id}/dismiss` | `curate` | ban. It writes only the hold. |

### Stable log prefixes

`DiscoveryIdentityHoldRecorded`, `DiscoveryIdentityHoldKept` (an already closed hold was not reopened), `DiscoveryIdentityHoldResolved`, `DiscoveryIdentityHoldResolveFailed`, `DiscoveryIdentityHoldDismissed`.

### Set playlist scope (UI only)

"Set playlist scope for this podcast" on a hold is a website action over the existing podcast PATCH (`youTubePlaylistId`, or `additionalYouTubeChannels[].youTubePlaylistId`), so later videos from that channel resolve on their own through the playlist-membership rule. No new endpoint.

## Contract and release train

New DTOs (`[ExportContract]`): `DiscoveryIdentityHoldsResponse`, `DiscoveryIdentityHoldDto`, `DiscoveryIdentityHoldCandidateDto`, `DiscoveryIdentityHoldResolveRequest`. `POST DiscoveryCuration` is unchanged, but an item that is held reports `results[].message = "IdentityHoldOpen"` (an existing `AcceptError` item with that message and no error text). Deploy order **RPP -> Api -> website**; the new routes are additive, so RPP can ship before the Api Worker route and the website picker exist (the holds then simply wait, listed once the routes are proxied).

## Operators

Provision the `DiscoveryIdentityHolds` container (`Infrastructure/cosmos-db.bicep`) and app setting `cosmosdb__DiscoveryIdentityHoldsContainer` (`functions.bicep`) **before** the Api that records holds is deployed: with the container missing, recording a hold throws, the item falls back to a plain `Error` outcome (as before this change) and nothing else is lost. Provisioning is Jon's step (`run_provision`); do not bypass the provision latch.

## Companions

- **Api (Worker routes):** proxy `GET DiscoveryCuration/holds`, `POST DiscoveryCuration/holds/:id/resolve` (body `{ podcastId }`), `POST DiscoveryCuration/holds/:id/dismiss`, passing the Auth0 bearer through; add the three routes to its route table, the permission map (`curate`) and contract fixtures.
- **Website:** Discovery tab badge from `holds.count`, a notice while `count > 0`, a hold card (title, thumbnail, channel, `Choose podcast` dropdown pre-selected from `preselectedPodcastId`), resolve and dismiss actions, re-GET after a 202; the shared picker component with the Submit URL 409 candidates flow; the "Set playlist scope for this podcast" action over the podcast PATCH.
