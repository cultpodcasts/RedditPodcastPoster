# ADR 0009: The playable audit log is embedded on the playable

- **Status:** Accepted: Jon, 22, 23 and 27 Dec 2026 (#1937). Writer built and shipped off.
- **Related:** #1937 (design: [playable-audit-log.md](../playable-audit-log.md)), #1988, #2190 (indexing), #2191 (writer), cultpodcasts/Api#412 (agent audit log)

## Decision

Every actual change to an episode, TV episode, news report or film appends one `AuditRecord` to an `auditLog` member on that document, in the same write.

- Embedded, with no log container (22 Dec). Full history: no cap, pruning or `ttl` (23 Dec).
- The stored document is the only source of the log. A caller's copy never replaces it, whether or not the writer is on.
- A record holds values of at most 256 characters and is at most 1 KB; descriptions and artwork are named only.
- `/auditLog/*` is not indexed (27 Dec, O1).
- At 500 KB an item is warned about; at 1.5 MB it stops taking records and is still saved (27 Dec, O2).
- The agent audit log's copy of a deleted record includes its history, and no read tool returns it (27 Dec, O3).
- `auditLog` is never published.

## Consequences

- A record needs the stored document, so the writes that record read it first.
- Past 1.5 MB history is lost for that item until it is looked at.
- The writer is configured by `playableAudit:Enabled`, absent meaning off. It is not to be turned on until the indexing exclusion is live and moves carry the log.
