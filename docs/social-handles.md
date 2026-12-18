# Twitter / Bluesky handles on series entities (#1897)

One pure function, `SocialHandle` (`RedditPodcastPoster.Models/Social/SocialHandle.cs`), normalises and validates every stored Twitter / Bluesky handle field. Write routes using it: podcast PATCH, person PATCH and create (`PersonFactory.NormalizeHandle(handle, network)`, network required), news organisation, news show, TV show and film PATCH. The website mirrors the same table (cultpodcasts/website#792).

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

## Write contract

- Field omitted (null): unchanged. Blank or only `@`: cleared. Twitter clears to `""` on podcasts and publishers; Bluesky clears to `null`; people clear both to `null`.
- Invalid value: the PATCH/create answers 400 with a message only (no resource body, CQRS). Messages: `Invalid twitterHandle '<token>': a Twitter handle is 1-15 letters, digits or underscores.` and `Invalid blueskyHandle '<token>': a Bluesky handle is a domain of dot-separated labels such as name.bsky.social.` Nothing is saved.
- Vectors: `sheffieldstar` -> `@sheffieldstar`; `https://x.com/sheffieldstar/status/1` -> `@sheffieldstar`; `https://x.com/home` -> 400; `thestar.bsky.social` -> `@thestar.bsky.social`; `https://bsky.app/profile/a.bsky.social/post/1` -> `@a.bsky.social`; `thestar` -> 400; `https://x.com/foo` as Bluesky -> 400. Full list: `SocialHandleRules` (People.Tests).

## Posting

Posters do not normalise at read time: `TweetBuilder` and `BlueskyEmbedCardPostFactory` post the stored value. The only guard is that the Bluesky factory does not tag a stored parent handle that fails `SocialHandle.Validate` (logs a warning). Unprefixed values saved before this change are repaired by the data-fix ticket #1896.
