# Twitter / Bluesky handles on series entities (#1897)

One pure function, `SocialHandle` (`RedditPodcastPoster.Models/Social/SocialHandle.cs`), normalises and validates every stored Twitter / Bluesky handle field. Routes using it are listed under Coverage. The website mirrors the same table (cultpodcasts/website#792).

## Rules

| Step | Twitter | Bluesky |
|---|---|---|
| Split | on whitespace and commas | same |
| URL | `https://(www.\|mobile.)?(x\|twitter).com/<name>[/...]` becomes `<name>`, unless `<name>` is a reserved page segment (below): it then stays a URL and is invalid | `https://(www.)?bsky.app/profile/<name>[/...]` becomes `<name>` |
| Prefix | strip all leading `@`, add exactly one | same |
| Clean | drop lone `@`; drop case-insensitive duplicates keeping the first spelling | same; also strip trailing dots |
| Valid | `[A-Za-z0-9_]{1,15}` | dot-separated labels (letters, digits, inner dashes), at least two; no slash, colon, space or empty label |
| Join | one space | one space |

Case is kept and nothing is appended: a bare no-dot Bluesky name (`thestar`) is invalid, never completed to `.bsky.social` (Jon, 18 Dec 2026).

Reserved Twitter segments: intent, home, search, i, hashtag, share, explore, settings, notifications, messages, login, signup, compose, tos, privacy, about, download, lists, topics.

## Coverage (writer inventory, #1897)

Covered (validate -> 400, then normalise on save): podcast PATCH (`PodcastUpdateService` + `PodcastChangeApplier`), person PATCH and person create (`PersonUpdateService`, `PersonCreateService`, `PersonFactory`), news organisation PATCH (`NewsOrganisationService`), news show PATCH (`NewsShowService`), TV show PATCH (`TvShowService`), film PATCH (`FilmService`); the four catalogue routes share `PublisherChangeApplier`. Each has a BusinessRules test (`SocialHandleRouteRejectionRules`, `SocialHandleNormalisationRules`, `SocialHandleRules`).

Not covered, with the reason:
- **Podcast create:** this repository has no podcast create route. `RequestModelExtensions` line 73-74 is the PATCH mapping (`PodcastChangeRequest.ToModel`). Podcasts are created by `PodcastFactory` (URL submit, indexing, discovery), which never sets a handle; handles reach a podcast only through the PATCH route above. If a create route that accepts handles is added, it must call `SocialHandle.ValidateHandles` and `Normalise`.
- **News organisation, news show, TV show and film create:** `NewsShowCreateRequest` and `FilmCreateRequest` carry no handle fields, and the news organisation and TV show create paths do not set handles; handles are set only by PATCH.
- **`CatalogueParentKindMapper.CopyPublisher`, `Podcast` clone, `CatalogueIndexingSource` projection:** copy an already-stored value between entities (kind transfer, projection); no user input, so no re-validation. Legacy bad values are carried along until #1896 repairs them.
- **Tools, Uploader, seed and backup files:** no writer of these fields found (`grep` of every `TwitterHandle` / `BlueskyHandle` use); backups and snapshots are read-only.
- **Posters (`TweetBuilder`, `BlueskyEmbedCardPostFactory`):** read only, see Posting.
- **Hash tags** are unchanged by this work (already normalised by `PlayableChangeApplier.NormaliseHashTag`); **stored data repair** is #1896, out of scope.

## Write contract

- Field omitted (null): unchanged. Blank or only `@`: cleared. Twitter clears to `""` on podcasts and publishers; Bluesky clears to `null`; people clear both to `null`.
- Invalid value: the PATCH/create answers 400 with a message only (no resource body, CQRS). Messages: `Invalid twitterHandle '<token>': a Twitter handle is 1-15 letters, digits or underscores.` and `Invalid blueskyHandle '<token>': a Bluesky handle is a domain of dot-separated labels such as name.bsky.social.` Nothing is saved.
- Vectors: `sheffieldstar` -> `@sheffieldstar`; `https://x.com/sheffieldstar/status/1` -> `@sheffieldstar`; `https://x.com/home` -> 400; `thestar.bsky.social` -> `@thestar.bsky.social`; `https://bsky.app/profile/a.bsky.social/post/1` -> `@a.bsky.social`; `thestar` -> 400; `https://x.com/foo` as Bluesky -> 400. Full list: `SocialHandleRules` (People.Tests).

## Posting

Posters do not normalise at read time: `TweetBuilder` and `BlueskyEmbedCardPostFactory` post the stored value. The only guard is that the Bluesky factory does not tag a stored parent handle that fails `SocialHandle.Validate` (logs a warning). Unprefixed values saved before this change are repaired by the data-fix ticket #1896.
