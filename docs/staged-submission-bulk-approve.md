# Staged submissions: supervisor bulk approve

Part of the staged-submissions epic (#1211), slice B of #1686 (ticket #1802). Jon's decision, 12 Dec 2026 (option B):
a supervisor can approve many items awaiting supervisor review in one call.

## Route

`POST /StagedSubmissions/bulk-approve`

- Behind `submitStaging:Enabled`. With the flag off the route answers 404 to every caller, before any auth check, exactly
  like its siblings (`approve`, `return`, `commit-high-confidence`).
- Scopes `supervise` or `admin`. A caller holding `curate:supervised` is never a supervisor, even if they also hold
  `supervise` or `admin` (same `IsSupervisor` rule as `POST StagedSubmissions/{id}/approve`, #1746). Anyone else gets 401.
- The path is kebab-case and sits beside `commit-high-confidence`. It is a fixed segment, so it cannot clash with the
  `{stagedSubmissionId:guid}/approve` route.

## Request

```json
{
  "items": [
    { "id": "6f1c...", "etag": "\"0000a1b2-...\"" },
    { "id": "9d4e...", "etag": "\"0000c3d4-...\"" }
  ]
}
```

- `items` is required and non-empty, with at most **50 distinct ids** (`StagedSubmissionBulkCommitter.MaxPerCall`, the
  constant #1748 introduced for "Add all high-confidence"). More than 50 distinct ids is a 400 and nothing is approved.
  A repeated id counts once and is approved once (the first entry's ETag wins).
- Each item names its own `etag`: the value the single-item route takes as `If-Match`. It is the supervisor's proof of
  which version of the item they saw. A blank `etag` is never treated as "no check" (the committer reads a null ETag as
  "skip the check"); that item is reported `Conflict` and the single-item approve is not called for it.
- Why the ETag is in the body: one request cannot carry 50 `If-Match` headers. The semantics are unchanged.

### Known gap: the client cannot read an ETag today

`GET StagedSubmissions/{id}` and the list return `StagedSubmissionDto`, which has no ETag, and the controller sets no
`ETag` response header. So `POST StagedSubmissions/{id}/approve` (which needs `If-Match`, 428 without it) has the same
gap: a client can only supply a value it has been given, and none is exposed. This slice does not invent a new contract:
it mirrors the single route's per-item precondition exactly and flags the gap. Exposing the ETag on the staged read
model (or an `ETag` header on GET) is a separate, cross-repo change (Api#351 / website), and it unblocks the single
approve and return routes as well as this one. It is tracked as #1817 (expose the ETag on the staged read model); until it
lands, no client can obtain the ETags this route needs.

## Processing

Sequential, in request order, like `commit-high-confidence`. Each item goes through the existing
`IStagedSubmissionCommitter.ApproveSupervisorReview`, so there is **one** approve path:

```mermaid
flowchart TD
    R[POST bulk-approve] --> F{submitStaging on?}
    F -- no --> N404[404]
    F -- yes --> S{supervise or admin, not curate:supervised, has subject?}
    S -- no --> N401[401]
    S -- yes --> V{1 to 50 distinct ids?}
    V -- no --> N400[400, nothing approved]
    V -- yes --> L[For each distinct item, in order]
    L --> E{ETag present?}
    E -- no --> C1[Conflict, committer not called]
    E -- yes --> A[ApproveSupervisorReview id, etag, supervisor]
    A -- throws --> RJ[Rejected: failed, can be retried]
    A -- outcome --> O[Outcome carried through]
    C1 --> L
    RJ --> L
    O --> L
    L --> OK[200 with per-item outcomes]
```

What the single path already guarantees per item (and so the bulk call inherits):

- ETag-guarded: a stale item (its ETag moved on) is `Conflict` and is skipped, never forced.
- State-guarded: only `AwaitingSupervisorReview` (or an expired `Committing` lease, which resumes) commits; anything
  else is `NotStaged`.
- Permission-guarded: a supervisor not named on the item is `NotPermitted`.
- Every committed item attaches **all** of its stored URLs (#1686 slice A, `docs/staged-submission-commit-urls.md`), and
  the per-URL outcomes (`Attached`, `Conflict`, `NotMatched`, `Failed`) are returned on the item's `result.urls`.
- An item that throws is reported as `Rejected` ("The approve failed; it can be retried.") and the next item runs. A
  cancelled request stops and propagates the cancellation instead.

## Response

Status **200** whenever the request was valid and run. The per-item result is in the body, as for
`commit-high-confidence`; a batch with a mix of outcomes has no single honest status, and a 4xx/5xx for one bad item
would hide the others. 400 is only for a malformed request (no body, no items, a null entry, over the cap).

```json
{
  "items": [
    {
      "id": "6f1c...",
      "committed": true,
      "result": {
        "outcome": "Committed",
        "kind": "Episode",
        "parentId": "…",
        "childId": "…",
        "parentCreated": false,
        "urls": [{ "url": "https://…", "outcome": "Attached" }]
      }
    },
    { "id": "9d4e...", "committed": false, "result": { "outcome": "Conflict", "parentCreated": false } }
  ],
  "committed": 1,
  "notCommitted": 1,
  "notAttempted": 0
}
```

- `result` is the same `StagedSubmissionCommitOutcomeDto` the single approve answers. The issue's categories map to
  `outcome`: committed `Committed`, conflict `Conflict`, not permitted `NotPermitted`, not found `NotFound`, failed
  `Rejected` (a thrown or refused commit), and `NotAttempted` (left unstarted by the time bound, see Limits); `NotStaged`, `InProgress`, `AlreadyExists` and the validation outcomes can also
  appear exactly as on the single route.
- `committed` per item, and the `committed` / `notCommitted` totals, count **only** items now committed (#1749); `notCommitted` is attempted items that did not commit, and `notAttempted` is the items the time bound left unstarted. A
  conflict, a refusal and a failure are never successes.
- CQRS: this is a command. The body carries outcomes and the ids written, never the staged documents; the caller GETs an
  item to read it.

## Idempotency and retries

- Approving a committed item again does not write anything again: its ETag has moved on, so a retry of the same batch
  reports those items `Conflict` (or `NotStaged`), and only items that did not commit are attempted afresh. A client
  that lost a response re-reads the items for their new ETags (possible only once #1817 exposes them), then sends the
  remainder. An item reported `NotAttempted` was never touched, so it is resent with its **same** ETag.
- A repeated id inside one request is approved once.
- Each item is its own unit: a failure never rolls back an item that already committed.

## Limits

- Two items in one batch that each propose the same **new** parent are approved independently from their stored
  decisions, so each follows the single-item rule for its own new parent. (The high-confidence bulk shares a created
  parent between same-name items, #1752; approve runs from stored decisions and does not rewrite them.)
- The 50 cap is on distinct ids per request, not on successes: an explicit list cannot starve later items the way an
  open-ended list could (#1753).
- **Time bound.** A call has a wall-clock budget of `submitStaging:BulkApproveBudgetSeconds` (default **150 s**), checked
  *between* items against an injected `TimeProvider`. The HTTP front end gives up at about 230 s and `host.json` sets no
  `functionTimeout`; if it gave up mid-batch the supervisor would get no outcomes while commits kept running, and a
  retry would report them `Conflict`. Once the budget is spent no further item is started, and each remaining item is
  reported **`NotAttempted`** ("Left for the next call (time budget spent); resend with the same ETag."): never
  `Conflict`, never counted as committed or as not committed, counted in the response's `notAttempted`. The supervisor
  resends only those items with the same ETags. An item already started is never interrupted, and the **first item
  always runs** even with a zero budget, so every call makes progress. A `BulkStagedApproveBudgetSpent:` warning is
  logged (stable prefix, App Insights keys off it) with how many were left.
  - *Estimate, not a measurement:* the last item can start at 150 s and still run on, so the budget leaves about 80 s
    for it. A multi-URL commit is about a catalogue write, a lease renewal, a lookup per extra URL and indexing, so
    roughly 2 to 5 s typically (one URL-attach budget is 120 s at worst, which is why 150 s is the budget and not
    200 s). The elapsed time of each call is logged so the number can be tuned.

## Where a supervisor client gets the ETag (#1817)

The ETag is read-model data on a query (not a command result). The contract is an **`etag` property on
`StagedSubmissionDto`**, on the single GET (`GET StagedSubmissions/{id}`) **and on every list item**
(`GET StagedSubmissions`), so a list alone can feed bulk-approve. It is in the `[ExportContract]` set (generated
TypeScript, JSON Schema and Zod). The value is the stored Cosmos `_etag` verbatim, quotes included, which is exactly what
the write routes validate. Send it back unchanged as `If-Match` on `approve`, `return` and `commit`, and as
`items[].etag` on `bulk-approve`. Omitted when the stored item has none. Read it again after any change: a stale value is a
`Conflict` (412 on the single routes, `Conflict` per item on bulk-approve).

The single GET additionally sets an `ETag` response header with the same value (a convenience; the property is the
contract, because a header cannot carry per-item values for a list).

Api#351 (Worker) plan: pass the `etag` field through unchanged in the GET and list bodies. If the `ETag` header is
forwarded too, browsers need `Access-Control-Expose-Headers: etag`. Forward `If-Match` on approve, return and commit.

## Companion

The Api worker needs a forward for the new route (cultpodcasts/Api#351).
