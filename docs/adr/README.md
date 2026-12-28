# Architecture decision records

Short records of structural decisions for this repo.

| ADR | Title | Status |
|-----|-------|--------|
| [0001](0001-folder-equals-namespace.md) | Folder equals namespace | Accepted |
| [0002](0002-separate-catalogue-content-containers.md) | Separate Cosmos containers per catalogue content family | **Accepted** (2026-09-23) |
| [0003](0003-unified-playable-search-document.md) | Unified playable search document with `contentKind` facet | **Accepted** (2026-09-23) |
| [0004](0004-scraper-content-classification-outline.md) | Scraper content classification rules | Outline (CLS-001…008 signed 2026-09-23; validate before Phase 3) |
| [0005](0005-file-key-claims-committed-permanent.md) | FileKeyClaims committed rows are permanent | **Accepted** (2026-11-28) |
| [0006](0006-film-file-key-collision-manual.md) | Film public file-key collisions stay manual | **Accepted** (2026-11-28) |
| [0007](0007-staged-submissions-container-and-lifecycle.md) | Staged submissions container and lifecycle | **Accepted** (2026-12-06) |
| [0008](0008-news-organisation-owns-podcasts.md) | A news organisation owns podcasts (NewsPodcast entity) | **Accepted** 2026-12-24 (design only; waits for D1 search) |
| [0009](0009-playable-audit-log.md) | The playable audit log is embedded on the playable | **Accepted** (2026-12-27) |

Catalogue content-types epic: [catalogue-content-types-epic.md](../catalogue-content-types-epic.md). Product type for one-off documentaries is **Film** (not Movie).
