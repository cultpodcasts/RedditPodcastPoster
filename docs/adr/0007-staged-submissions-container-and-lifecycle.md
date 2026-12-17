# ADR 0007: Staged submissions container and lifecycle

- **Status:** Accepted
- **Date:** 2026-12-06 (Jon)
- **Related:** #1211 (epic), #1679, #1698, #1685, #1686, #1687; entry doc [staged-submissions.md](../staged-submissions.md)

## Context

A URL submit wrote to the catalogue immediately. A wrong guess (the kind, or a new parent for a link whose owner was unknown) created unwanted podcasts and episodes that then had to be cleaned up.
Platform links (Spotify, Apple, YouTube) with an unrecognised owner needed a curator to steer the kind and parent before anything was created.

## Decision

Option A: hold a submit in a dedicated `StagedSubmissions` Cosmos container until a curator confirms **Add**; nothing is written to the catalogue until then.

1. **Container and lifecycle.** One document per submit (partition `/id`). States Staged, AwaitingSupervisorReview, Committing, Committed, Discarded. Close keeps an item pending for **14 days** from its last write;
   discard is explicit and needs a reason; finished items are kept 7 days. Expiry is Cosmos per-item `ttl` set by the repository from the state.
2. **Claims.** `StagedSubmissionClaims` holds a 120-second lease per normalised URL so concurrent submits of one link stage once (#1698). It is kept out of backups, DatabasePublisher and search.
3. **Roles.** A SupervisedCurator's Add creates a supervisor review (AwaitingSupervisorReview) rather than committing; a supervisor (`supervise` or `admin`) approves or returns it.
4. **Commit.** ETag-guarded (`If-Match`), with a `Committing` lease and pre-allocated ids (`StagedSubmissionPlanIds`) so a retry of a committed item writes nothing new (`AlreadyCommitted`). Every stored URL is attached with one outcome per URL (#1686).
5. **Flag.** Staging sits behind `submitStaging:Enabled` (default off); off, behaviour is unchanged and the staged read and supervisor routes are 404, but a full curator's commit and discard still work on pending items (#1844) and a supervised Add is rejected (#1849). The flip is an IaC change that Jon merges (#1687).
6. **Rules.** Steering never turns on index-all-episodes; YouTube steering claims the channel only; BBC `/news/` links are rejected; unknown Spotify or Apple owner preselects podcast episode; UTC `Z` date-times.

## Consequences

- Two extra containers. `StagedSubmissions` is backed up by CosmosDbDownloader; `StagedSubmissionClaims` is not. A new container must be in `CosmosContainerBackupCatalogue` (a business-rules test enforces it).
- With the flag off nothing staged can be read, but pending items can still be committed (full curator) or discarded (#1844); items otherwise wait out their ttl. Rollback is flag off, not deletion.
- A staged item is a read model plus commands (CQRS): commands answer an acknowledgement or outcome, clients GET the item.
- The cost is a second write path (stage then commit) and a ttl-based clean-up that must be understood before anyone purges the container by hand.

## Rejected options

Options B and C of the design proposal (v4, `/workspace/proposals/staged-submissions-proposal.md` on the box, not in this repo) were not chosen; option A is the one Jon accepted on 6 Dec 2026. Their detail is not restated here: copy it from the proposal if this ADR needs it.
