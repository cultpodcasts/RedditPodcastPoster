# Episode language re-detection report (#1957 slice A)

Read-only console `EpisodeLanguageRedetectReport` (see [Console-Apps/README.md](../Console-Apps/README.md)). Jon runs it; agents never run it against production. It writes nothing: no repository save, patch or delete, no search, no network write. The apply (re-categorisation through the curator PATCH, batched, backed up, per podcast) is slice B, filed after the report is reviewed.

## Rules it follows

- `Episode.Language` null is English ([episode-language.md](episode-language.md)). The report shows null as `en (null = English)` and never reads it as the podcast default.
- The detector is `CatalogueLanguageDetector` run on the episode title and description only (the parent's text would pull every episode toward the parent's language). YouTube's declared language (#1926) is not used.
- A null detection (English or not confident) is `undetected`, never a mismatch.
- A disagreement on a language whose function-word list has no native review is `disagree, unreviewed` and is not authoritative. Default set: `nr st tn ts ve nso` (#1797), plus `ss` (#1796) and `da`, `no` (agent-authored). `--unreviewed-language` (repeatable) replaces the whole set: after a list is reviewed, pass every language that is still unreviewed. The apply tool ignores the option and changes only when `LanguageComparison.DefaultUnreviewed` is edited.
- Removed podcasts are left out, unless one is named with `--podcast`.
- Scope is all podcasts unless `--podcast <name or file key>` is given (repeatable). There is no built-in "African" list.
- Counts only: no podcast-level majority or default recommendation.

## Read volume

One podcast query (all, or one per `--podcast`), then one projected single-partition episode query per podcast (id, title, description, language; not-removed only). Reading stops at `--max-episodes-per-podcast` (default 5000), so no further page is fetched past the cap; a capped podcast is marked `CAPPED`.

## Evidence scoring (#1972)

The detector (`CatalogueLanguageDetector`) is unchanged, so submit and staged-commit behave as before. The report grades each disagreement with `CatalogueLanguageEvidenceScorer` (function words matched for the detected language, re-read from the episode title and description):

- A word of 1 or 2 letters carries no weight (a length rule, not a list).
- A word listed for more than one language's function-word list carries half weight (computed from the lists; the one ambiguity rule); a word of 5 or more letters earns an extra half; a weighted word in a title adds one.
- Strength: Strong needs at least 2 weighted words and score 4 or more; Moderate 2 or more; otherwise Weak. A script detection or a language with no word list is Strong (nothing to weigh).
- **Podcast agreement:** among a podcast's episodes stored in the same language, one flagged episode of at least three is `lone` (drops one tier); two or more flagged to the same language, at least half of them, is `corroborated` (Moderate rises to Strong). Fewer than three episodes is `not applicable`.

Output changes (additive): the per-podcast line ends with `; disagree-weak N`; a Weak final disagreement on a reviewed language is `[disagree, weak evidence]` (not counted under `disagree`, not authoritative; unreviewed languages stay `unreviewed`); every disagreement row and sample row ends with `evidence <strength> (score, words, title match); podcast agreement <x>; final <strength>`. Slice B ([apply](episode-language-redetect-apply.md)) takes only `[disagree]` rows, never weak or unreviewed ones.

Tuning check against the first full run (counts only, estimated from its matched-word lists, before the lone-flag rule): of 138 en to pt flags 134 grade Weak, all 7 cs to fil, 2 of 3 fr to pt and 10 of 11 fr to es, and 9 of 49 en to es; Agora Quantica BCN, BILD Promis, AFP, AFP Deutsch and BLAST rows grade Strong or Moderate, Soli rows are Strong or Moderate apart from one Weak row. About 168 of 370 disagreement rows grade Weak.

**Literals:** the scorer holds no word list. The per-language function-word lists in `CatalogueLanguageDetector.LatinWords` (plus its script ranges) are the only literals; the scorer reads them and derives every weight from the data (distinct matched words, word length, title match, cross-list sharing, podcast agreement). Those lists change only when Jon agrees (new languages, native reviews #1796 / #1797); the scorer needs no change when they do.

## Design only: YouTube and Spotify language metadata as a second signal

Not built. YouTube's `defaultAudioLanguage` / `defaultLanguage` and Spotify's episode `language` are free metadata that could confirm or contradict the text detector. Proposal for a later ticket: store nothing new at report time; fetch only for rows already graded Moderate or Weak (a bounded set), compare, and show it as an extra column. Agreement with the text detector would raise a Weak or Moderate flag to Strong; a declared language equal to the stored language would keep it Weak; absent metadata means no change. Declared language stays a fallback only (#1926) and is never authoritative alone, since uploaders often leave it at the default. It needs network and credentials, so it is outside the read-only report until agreed, with a quota cap and a per-podcast limit as in the catalogue lookups.
