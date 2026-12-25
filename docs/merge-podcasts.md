# Merging two podcasts (#1921)

Only the preview exists (#2036), with its Worker route and website view. The merge command, its job, lock and undo are still to do on #1921.

## Preview

`GET podcast/{targetId}/merge-preview?sourceId={sourceId}`, admin. A query: nothing is written.

400: the same podcast twice, a removed podcast, or a missing `sourceId`. 404: either podcast unknown.

Each source episode gets one `action`:

| Action | When |
| --- | --- |
| `Move` | No target episode matches |
| `Merge` | One target episode matches, by the indexer's own matching (`IEpisodeMerger.FindMatch`, using the target's `episodeMatchRegex`) |
| `Conflict` | `SeveralMatches`; the match is removed or held (`TargetRemoved`, `TargetHeldForApproval`); the two carry different Spotify, Apple or YouTube ids (the indexer's matcher never matches those, so the preview looks again by title, length and release without the source's platform ids); or two source episodes match one target (`SameTargetAsAnother`) |
| `LeftBehind` | The source episode is `Removed` or `HeldForApproval`, as move-to-podcast refuses these |

`hasPostState` marks episodes that were posted, tweeted or posted to Bluesky; a merge must carry that state (`PostStateCarry.Carry`).

`differences` lists the podcast settings that differ (name, publisher, language, the regexes, service ids, channels and handles, and similar). Empty and unset count as the same.

Not modelled: two source episodes that duplicate each other but match nothing in the target both show as `Move`. Each source episode is matched as the incoming one, and a late YouTube upload is only matched to stored audio that way round: when the source holds the audio and the target the upload, the row shows `Move`, so which podcast is kept changes what counts as a duplicate.
