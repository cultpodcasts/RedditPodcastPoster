# Episode language re-detection apply (#1966)

Console `EpisodeLanguageRedetectApply`, slice B of #1957. It corrects `Episode.Language` on old episodes that the [report](episode-language-redetect-report.md) flags, after a curator has checked each one. Jon runs it; agents never run it against production. Building it is not an approval to run it.

Scope rules (Jon, 23 Dec 2026): correct old episodes only and leave the show language as English. Only the reviewed episodes get `Episode.Language` set; no `ApplyPodcastDefaultLanguageChange` and no other field. Check each episode really is in that language: some news networks broadcast in several, so the language is never assumed from the network or show. `null` means English ([episode-language.md](episode-language.md)).

## Steps

1. **Plan.** Name the shows and languages. Only `[disagree]` rows of the report's own classifier are taken: never weak or unreviewed ones, never a removed episode. Naming a removed podcast is refused.
   `dotnet run --project Console-Apps/EpisodeLanguageRedetectApply -- --plan lang.json -p "<show>" -p "<show>" -l es -l it`
2. **Review.** Read every episode in `lang.json` and delete any item that is not in that language. An existing plan file is never overwritten.
3. **Dry run.** `-- --plan lang.json`. It shows what would change and prints the approval phrase. The phrase is a hash of the changes, so editing the plan needs a new one.
4. **Back up.** Run `CosmosDbDownloader` with episodes included.
5. **Apply.** Set the user secret `curator:token` to a fresh curator token (never pass it as an argument), then
   `-- --plan lang.json --apply --approval "APPLY-LANGUAGE <n> <hash>" --backup-dir <dump folder>`
6. **Revert** if needed. Each apply run writes `lang.revert-<time>.json`: the plan that undoes what that run wrote, and nothing it skipped. A run that stopped and was run again leaves one file per run, so revert each. Dry-run the file, then apply it with its `REVERT-LANGUAGE` phrase and `--backup-dir` set to the dump used for that apply (its age does not matter). A revert run writes `....redo-<time>.json`, which applies again like any plan.

A write that timed out, got an answer other than 202 or a 4xx refusal (a 502 or 504, say) or could not be read back is unconfirmed: it stays in the record, so check that episode before reverting.

## Safeguards

- Refuses to write without the matching phrase, a token, an https (or localhost) `--api`, and a backup that holds, for every planned episode, the language from before the apply (under 12 hours old to apply).
- An apply only sets a code the detector can return and whose word list is reviewed.
- At most `--max-per-podcast` changes (default 25) per podcast.
- Each episode is read again first; one that is removed, already set or changed since the plan is skipped.
- Each write is read back from Cosmos; the first refused, failed, timed-out or unconfirmed write stops the run.
- A write the route accepts without reporting the search indexer as `Executed` is listed under `NOT RE-INDEXED` and the run exits non-zero. A rerun skips it as already set, so re-index those episodes from that list.
- The only write is the curator PATCH, so search is re-indexed as for any curator edit (and the homepage is republished for a recent release). Reads are Cosmos point reads plus, when planning, one projected single-partition query per named podcast.
