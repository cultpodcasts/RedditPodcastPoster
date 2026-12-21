# Episode language re-detection report (#1957 slice A)

Read-only console `EpisodeLanguageRedetectReport` (see [Console-Apps/README.md](../Console-Apps/README.md)). Jon runs it; agents never run it against production. It writes nothing: no repository save, patch or delete, no search, no network write. The apply (re-categorisation through the curator PATCH, batched, backed up, per podcast) is slice B, filed after the report is reviewed.

## Rules it follows

- `Episode.Language` null is English ([episode-language.md](episode-language.md)). The report shows null as `en (null = English)` and never reads it as the podcast default.
- The detector is `CatalogueLanguageDetector` run on the episode title and description only (the parent's text would pull every episode toward the parent's language). YouTube's declared language (#1926) is not used.
- A null detection (English or not confident) is `undetected`, never a mismatch.
- A disagreement on a language whose function-word list has no native review is `disagree, unreviewed` and is not authoritative. Default set: `nr st tn ts ve nso` (#1797), plus `ss` (#1796) and `da`, `no` (agent-authored). Override with `--unreviewed-language` (repeatable) when a list is reviewed.
- Scope is all podcasts unless `--podcast <name or file key>` is given (repeatable). There is no built-in "African" list.
- Counts only: no podcast-level majority or default recommendation.

## Read volume

One podcast query (all, or one per `--podcast`), then one projected single-partition episode query per podcast (id, title, description, language; not-removed only). Reading stops at `--max-episodes-per-podcast` (default 5000), so no further page is fetched past the cap; a capped podcast is marked `CAPPED`.
