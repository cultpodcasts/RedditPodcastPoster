# Merging two podcasts (#1921)

Only the preview exists (#2036), with its Worker route and website view. The merge command, its job, lock and undo are still to do on #1921; their proposed design, for review, is in [merge-podcasts-command-design.md](merge-podcasts-command-design.md).

## Preview

`GET podcast/{targetId}/merge-preview?sourceId={sourceId}`, admin. A query: nothing is written.

400: the same podcast twice, a removed podcast, or a missing `sourceId`. 404: either podcast unknown.

Each source episode gets one `action`:

| Action | When |
| --- | --- |
| `Move` | No target episode matches |
| `Merge` | One target episode matches, by the indexer's own matching (`IEpisodeMerger.FindMatch`, using the target's `episodeMatchRegex`). The source episode is tried as the incoming one and, when that finds nothing, each target episode is, because some rules (a late YouTube upload) match one way round only |
| `Conflict` | `SeveralMatches`; the match is removed or held (`TargetRemoved`, `TargetHeldForApproval`); the two carry different Spotify, Apple or YouTube ids (the indexer's matcher never matches those, so the preview looks again by title, length and release without the source's platform ids); or two source episodes point at one target (`SameTargetAsAnother`: every row that would merge into it; a row already in conflict keeps its own reason) |
| `LeftBehind` | The source episode is `Removed` or `HeldForApproval`, as move-to-podcast refuses these |

`hasPostState` marks episodes that were posted to Reddit, X or Bluesky (`PostStateCarry.HasPostState`); a merge must carry that state (`PostStateCarry.Carry`). A tweet skip reason alone is not a post.

`differences` lists the podcast settings that differ (name, publisher, language, the regexes, service ids, channels and handles, and similar). Empty and unset count as the same.

Not modelled: two source episodes that duplicate each other but match nothing in the target both show as `Move`.
