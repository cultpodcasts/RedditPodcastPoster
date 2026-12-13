# Rename a news show (#1414)

`POST newsshow/name/{identifier}` (and the `{*identifier}` twin for a name containing `/`) renames a news show.
Admin only (`["admin"]`), body `{ "newName": "..." }` (`CatalogueRenameRequest`). It is a command: the response is the
`CatalogueRenameResponse` (search-index run-state), never the news show. GET `newsshow/{id}` afterwards.

The identifier is the show's guid or its (globally unique, case-insensitive) display name. The show's display name is
its canonical URL segment on the site (`/news/{organisation}/{show}`).

## What it does (the shared `CatalogueRenameService.Rename`)

1. Refuses an empty name (400), a name containing `/` (500, as the other kinds), a name another news show already has,
   compared case-insensitively (409), and an unknown identifier (404).
2. Records the redirect in the Cloudflare KV redirect namespace: key `newsshow/{old}`, value the bare new name
   (`CatalogueRedirectKind.NewsShow`). The key does not include the organisation: show names are globally unique and a
   name cannot contain `/`, so it cannot collide with `news/`, `tv/`, `film/` or a podcast key, and it stays correct if
   the organisation is renamed. The redirect is not written while another show still has the old name.
3. Copies the new name onto the show's reports (`newsShowName`), saved before the show. Only the show's own reports in
   its organisation are touched.
4. Writes only `name` and `fileKey` on the show, as a single Cosmos patch (`INewsShowRepository.PatchRename`), so the
   indexer's `lastIndexed` / `latestReleased` / `indexing` are never overwritten. The stored `fileKey` is kept unless it
   is empty or a placeholder (`IFileKeyAllocator.RepairIfUnusable`).
5. Patches `newsShowName` on the reports' existing Azure Search documents (no schema change, nothing new in Azure). `seriesName` is the organisation name for a report and is not touched. D1
   search picks the renamed reports up on its normal drip.

## Rename back

The loop guard is the same as for every other kind: a rename whose new key (`newsshow/{newName}`) is already a redirect
source is refused (400) and nothing is changed. So renaming A to B and then B back to A is refused while `newsshow/A`
exists. Remove the stale key from KV by hand first (no automatic clean-up, as for the other kinds).

The website reads `newsshow/{old}` to redirect `/news/{org}/{old}[/...]` (cultpodcasts website, #1414 S1).
