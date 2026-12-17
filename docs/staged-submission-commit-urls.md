# Staged submissions: committing every stored URL

Part of the staged-submissions epic (#1211), slice A of #1686. Jon's decision, 12 Dec 2026: a discovery item with several
URLs must not lose any of them. Committing a staged item attaches every stored URL (Spotify, Apple, YouTube and the
others), not only `SubmittedUrl`. Dropping the others was a bug, not a choice.

## Rule

- A staged document keeps every URL of the discovery result in `normalisedUrls`. `submittedUrl` is the primary one the
  catalogue item is built from.
- The commit writes the item from `submittedUrl` exactly as before (single-URL commits are unchanged: no attach step,
  no URL outcome).
- Then each other stored URL gets **its own outcome**, in order, and none of them can undo or abort the commit:

| Outcome | Meaning |
| --- | --- |
| `Attached` | The URL is on the committed item: added through the normal submit path, or already there. |
| `Conflict` | The URL already belongs to a **different** item, or carries a different service id than the item already holds for that service (so it cannot be stored on it). It is left alone; the other URLs and the commit stand. |
| `NotMatched` | The submit path found no stored item to add it to (it would have created a second item), so nothing was written. |
| `Failed` | The submit was refused, threw, the stored URL is not a valid absolute URL, or the attach time budget ran out before it was tried. It can be added later. |

## How a URL is attached

```mermaid
flowchart TD
    A[Item written under its pre-allocated child id] --> L[Renew the Committing lease, ETag-guarded]
    L --> B[Each stored URL other than submittedUrl, once each, within the attach time budget]
    B --> C{ICatalogueOwnershipGuard.FindOwner}
    C -- owned by this item --> D[Attached]
    C -- owned by another item --> E[Conflict]
    C -- unowned --> F[IStagedSubmissionCommitWriter.AttachUrl: ONE plan-only submit]
    F -- rejected, language or identity hold, throws --> J[Failed]
    F -- service-link conflict, or matches another item --> E
    F -- not Enriched / AlreadyExists, including Created --> I[NotMatched]
    F -- AlreadyExists on this item --> D
    F -- Enriched on this item --> P{Plan writes only this item?}
    P -- yes --> Q[Commit that same plan] --> D
    P -- no --> I
```

The writer runs **one** plan-only submit and persists only the plan that submit returned. There is no second, persisting
match that could differ from the first: a concurrent write between the two, a transient lookup failure or a different
cross-service match cannot create a second item or touch another one. The state is decided before any id is compared
(a `Created` result carries a fresh id of its own, which is not another item), and the plan is refused unless every
write is the committed item's own save (its episode or playable) plus, for a podcast episode, the podcast it is filed
under.

What `EnrichOnly` does and does not do: the submit option is set for a TV show or news parent, where the planner honours
it as its own switch (a URL that matches nothing there produces no item). It is **not** what constrains a podcast
episode: the podcast planner does not honour it, so for podcasts the guard is the single plan plus the check above.
`DiscoveryUrlSubmitter.SubmitToParent` applies the same planner switch to extra URLs of a news or TV item.

The attach step has a time budget (`submitStaging:UrlAttachBudgetSeconds`, default 120 seconds, below the five minute
commit lease). The lease is renewed before the loop; once the budget has elapsed no further URL is started and each
remaining one is reported `Failed` ("not attempted", add later). A URL already in flight finishes.

## Idempotence and retries

- The per-URL outcomes are stored on the document's `commit.urls` (omitted when the item has one URL).
- A retry of a `Committed` item returns `AlreadyCommitted` with the stored outcomes and attaches nothing again.
- Resuming a `Committing` item whose lease expired re-runs the attach step: a URL that already landed on the item is
  found by its owner and reported `Attached` without a second write.

## Command outcome (CQRS)

`POST StagedSubmissions/{id}/commit` and `/approve` return the command outcome only. `StagedSubmissionCommitOutcomeDto`
gains an optional `urls` array of `{ url, outcome, message? }`, one per stored URL other than the submitted one. It is
absent for a single-URL item. The response never carries the staged document; the client GETs the item afterwards.
If the Api Worker re-shapes this body, it must pass `urls` through (cultpodcasts/Api#351; this repo does not touch the Api).
`StagedSubmissionCommitOutcomeDto` is an `[ExportContract]` type since #1861 (`urls` is optional in the generated contract).

## Submit options are aligned with the immediate submit (#1701)

Every `SubmitOptions` the commit writer builds (a new TV show / news organisation parent, the plan-only submit of the
child, and each `AttachUrl` plan-only submit) enforces the language gate and carries `SupportedLanguageCodes`. The list
comes from `SupportedLanguageCodeSource.Load`, the same source `SubmitUrlService` and `DiscoveryCurationSubmitService`
use: the stored `SupportedLanguagesConfig` singleton in `LookUps`, or `SupportedLanguagesConfig.CreateDefault()` when
none is stored. Without it every non-English language looked unsupported and a staged commit held where the immediate
submit would not.

| Option | Immediate submit | Staged commit |
| --- | --- | --- |
| `MatchOtherServices` | `true`, whether the owner is known or not | `true`, whether the parent exists or is new |
| `EnforceLanguageGate` | `true` | `true` |
| `SupportedLanguageCodes` | `SupportedLanguageCodeSource` | `SupportedLanguageCodeSource` |
| `LanguageChoice` | the curator's `add` / `continue` / `cancel` | the staged decision's `language`, parsed the same way |

A language hold rejects that item's commit; the curator answers on the staged item and recommits. The ticket's real-catalogue verification is covered by non-production fixtures in
`StagedSubmissionCommitLanguageGateRules` (the real `CatalogueLanguageGate` over the writer's options) and
`StagedCommitOptionsParityRules` (both option sets built from the same inputs).

## Not in this slice

- Supervisor bulk approve is #1802. The discovery Immediate branch (#1803) now records the parent id and indexes a news report, TV episode or film directly, exactly as the flag-off ingest does.
- The discovery Immediate branch also reports the flag-off message vocabulary (`DiscoverySubmitResultState` names via `ISubmitResultAdaptor`) and turns a refused or held persisting submit into an `Error` outcome (#1821). A discovery submit never sets a service-link conflict choice (it keeps `CreateNew`), so a `ServiceLinkConflict` hold or a `SplitOffEpisode` cannot come back from it; the hold is still guarded as an error, and `SplitOffEpisode` indexing (a toolbar `SubmitUrlService` concern) is not needed here (`DiscoveryImmediateVocabularyRules`).
- The real episode matcher is covered end to end by `StagedSubmissionAttachUrlRealMatcherRules` (#1805). The writer's `AttachUrl`
  drives the real `UrlSubmitter`, `UrlCategoriser`, `CategorisedItemProcessor`, `PodcastProcessor`, `EpisodeEnricher`,
  `EpisodeHelper` (including the #1806 late-upload rule), the language gate over in-memory
  repositories. The service-link conflict gate is wired but inert on this path (`AttachOne` uses the default `CreateNew`
  choice, so it returns Proceed, and a conflict hold can never come back, so `AttachOne` has no hold branch, #1823); the
  `Conflict` case comes from the matched-id check. A URL carrying a different Apple or Spotify id than the one the
  committed item holds (same title, release and duration) plans a second episode, so it is `NotMatched` and writes
  nothing. When a Spotify title search finds the committed item's own Spotify id for an Apple URL whose Apple id
  differs from the stored one, the matched item already exists and the plan writes nothing (the held id is never
  overwritten), so the URL is **not stored**: the outcome is `Conflict` ("The URL carries a different Apple id than this
  item holds", #1828, Jon's decision). The rule is generic: when the plan reports the item already exists, `AttachOne`
  compares the URL's Spotify, Apple or YouTube id with the id the matched episode holds for that service, and a
  different held id is a `Conflict`; an equal id (an idempotent retry) or a service the item holds no id for stays
  `Attached`. The other stored URLs are unaffected. Only the Spotify, Apple and YouTube lookups are fakes. It asserts the persisted episodes, not mock calls:
  a same-episode Apple URL and a late same-numbered YouTube URL are `Attached`; a different episode's Apple URL, and a
  different-numbered YouTube URL, are `NotMatched` and write nothing; an Apple URL held by another episode is a `Conflict`;
  a URL the item already holds is `Attached` without a write. No staging smoke is needed for these cases.
- The bulk high-confidence commit route still reports per-item outcomes only; its URL outcomes are in each item's
  `commit.urls`.
