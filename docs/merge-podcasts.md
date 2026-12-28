# Merging two podcasts (#1921)

The preview (#2036) has a Worker route and website view. The merge command and its job are built (#2180) but the Worker does not route them yet. Undo (#2181) is built and not routed by the Worker either. Design: [merge-podcasts-command-design.md](merge-podcasts-command-design.md).

A completed merge redirects `/podcast/{source}` pages to the target's (#2206), and moved and merged episodes' short links to the target's episode. No page redirect is written when both podcasts have the same name or another podcast keeps the source's name. A merge is refused when the target's name is itself a redirect source. The website does not yet send a **merged** episode's old page to the episode it was merged into (it shows the target podcast); no merge may be run until it does.

## Command

`POST podcast/{targetId}/merge` `{ "sourceId": "..." }`, admin. 202 `{ mergeId, statusPath }`. 400: the same podcast twice, a removed podcast or no `sourceId`. 404: either podcast unknown. 409: an episode conflicts, or a merge or kind transfer holds either podcast. Nothing is written then.

`GET podcast/{targetId}/merge/{mergeId}`, admin: `state` (`Queued`, `Running`, `Completed`, `Failed`, `Incomplete`), `moved`, `merged`, `leftBehind`, `failureReason`. The status is kept for 7 days after its last change.

- `Failed` or `Incomplete`: fix what `failureReason` says and send the command again. Work already done stays, and the new merge takes in the rest. Each merge has its own backup, kept 90 days.
- A job whose worker dies is delivered again by the queue and follows the plan saved with its backup.
- Before a source row is deleted it is read again. Post state is carried to the target. If anything else differs from what was copied, the row is kept and the merge fails; where the two copies of a moved episode differ, make them match and send the command again.
- The delete is conditional on the version just read (#2209). A change that lands in between keeps both rows and fails the merge; send it again.
- A queued message delivered again writes nothing once either podcast has been removed or merged elsewhere, or a kind transfer holds one.
- A merged episode's extra YouTube uploads and guests are added to the target episode.
- A target copy left by a stopped merge is backed up. A removed or held copy is not written to search.
- `leftBehind` episodes (removed or held) stay on the source podcast, which is marked removed with `mergedInto`.

## Undo

`POST podcast/{targetId}/merge/{mergeId}/undo`, admin. 202 `{ statusPath }`. 404: no such merge under that target. 409: the merge is still running, is already undone or wrote nothing, or a merge or kind transfer holds either podcast. It works for 90 days (the backup), after the status has expired too.

The status then reads `Undoing`, and `Undone` or `Failed` with `restored` and `skipped` (`{ id, reason }`).

- The source podcast is live again and its page redirect is removed. Its other fields are left as they are now.
- Moved and merged episodes go back under the source. A target episode loses only what the merge added.
- An episode changed since the merge is not touched; it is listed in `skipped`. Post state the merge carried stays.
- After `Failed`, send the undo again; finished rows are left alone.
- A merge whose source was removed by a later merge is refused until that later one is undone.

## Preview

`GET podcast/{targetId}/merge-preview?sourceId={sourceId}`, admin. A query: nothing is written.

400: the same podcast twice, a removed podcast, or a missing `sourceId`. 404: either podcast unknown.

Each source episode gets one `action`:

| Action | When |
| --- | --- |
| `Move` | No target episode matches, or the target already holds this episode id (an earlier merge stopped after saving it there) |
| `Merge` | One target episode matches, by the indexer's own matching (`IEpisodeMerger.FindMatch`, using the target's `episodeMatchRegex`). The source episode is tried as the incoming one and, when that finds nothing, each target episode is, because some rules (a late YouTube upload) match one way round only |
| `Conflict` | `SeveralMatches`; the match is removed or held (`TargetRemoved`, `TargetHeldForApproval`); the two carry different Spotify, Apple or YouTube ids (the indexer's matcher never matches those, so the preview looks again by title, length and release without the source's platform ids); or two source episodes point at one target (`SameTargetAsAnother`: every row that would merge into it; a row already in conflict keeps its own reason) |
| `LeftBehind` | The source episode is `Removed` or `HeldForApproval`, as move-to-podcast refuses these |

`hasPostState` marks episodes that were posted to Reddit, X or Bluesky (`PostStateCarry.HasPostState`); a merge must carry that state (`PostStateCarry.Carry`). A tweet skip reason alone is not a post.

`differences` lists the podcast settings that differ (name, publisher, language, the regexes, service ids, channels and handles, and similar). Empty and unset count as the same.

Not modelled: two source episodes that duplicate each other but match nothing in the target both show as `Move`.
