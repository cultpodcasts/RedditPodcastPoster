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
| `Conflict` | The URL already belongs to a **different** item. It is left alone; the other URLs and the commit stand. |
| `NotMatched` | The submit path found no stored item to add it to (it would have created a second item), so nothing was written. |
| `Failed` | The submit was refused, threw, or the stored URL is not a valid absolute URL. It can be added later. |

## How a URL is attached

```mermaid
flowchart TD
    A[Item written under its pre-allocated child id] --> B[Each stored URL other than submittedUrl]
    B --> C{ICatalogueOwnershipGuard.FindOwner}
    C -- owned by this item --> D[Attached]
    C -- owned by another item --> E[Conflict]
    C -- unowned --> F[IStagedSubmissionCommitWriter.AttachUrl]
    F --> G[Plan-only submit, enrich-only under the parent]
    G -- matches this item --> H[Persisting submit] --> D
    G -- matches another item --> E
    G -- would create / no match --> I[NotMatched]
    G -- rejected, language or identity hold, throws --> J[Failed]
```

The attach step is the same enrich-only rule the discovery submitter applies to an extra URL once an item exists
(`DiscoveryUrlSubmitter.SubmitToParent`): an extra URL may only enrich the item, never become a second one.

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
`StagedSubmissionCommitOutcomeDto` is not an `[ExportContract]` type yet, so the
TypeScript contracts do not change.

## Not in this slice

- Supervisor bulk approve (#1802) and the Immediate-branch fixes for discovery staging (#1803) are separate tickets.
- The bulk high-confidence commit route still reports per-item outcomes only; its URL outcomes are in each item's
  `commit.urls`.
