# Description regex tokens

A podcast's `DescriptionRegex` extracts the useful part of an episode description: when it matches, the
`body` named group (`${body}`) replaces the description; when it does not match, the description is left
unchanged.

The pattern may contain these recognised tokens, which are resolved **per episode** when the regex is applied:

| Token             | Replaced with                       |
|-------------------|-------------------------------------|
| `{episode-title}` | the episode's (raw) title           |
| `{podcast-name}`  | the podcast's name                  |

## Example: strip a leading episode title

Some podcasts start every description with the episode title, sometimes followed directly by the text with no
separator, for example:

```
<Episode title><Body text with no separator>
```

The website's **Episode title prefix removal** description-regex preset is:

```
^\s*{episode-title}\s*[-–—:|]?\s*(?<body>.*)$
```

It strips the title (and an optional `-`, `–`, `—`, `:` or `|` separator) from the start of the description and
keeps everything after it. It does not depend on any literal text after the title, and an episode whose
description does not start with its title is left unchanged.

## How tokens are resolved

All description regexes are built by `DescriptionRegexTokens.Create` (`RedditPodcastPoster.Models.Podcasts`).

- Only the exact, lower-case tokens are recognised. Any other `{...}` text, including regex quantifiers such as
  `{2}` or `{2,3}`, is left exactly as written.
- A token whose opening brace is escaped (`\{episode-title}`, i.e. an odd number of backslashes before `{`)
  is literal text, not a token, so a description that really contains `{episode-title}` can still be matched.
  `\\{episode-title}` (an escaped backslash) is a literal backslash followed by the token.
- The value is HTML-decoded and every character is `Regex.Escape`d, so `&`, `(`, `?`, `[`, `.` etc. in a title
  match literally and can never inject regex syntax or named groups.
- Whitespace in the value is trimmed, and each internal whitespace run matches any whitespace run (`\s+`) in
  the description (e.g. a line break where the title has a space).
- Apostrophes (`'` `’` `‘`), quotes (`"` `“` `”`), dashes (`-` `–` `—`) and `&` match their typographic and
  HTML-entity variants.
- The value is wrapped in a non-capturing group, so a quantifier after a token (`{episode-title}?`) applies to
  the whole value.
- A missing/blank value expands to `(?!)`, which never matches: the description is left unchanged and nothing
  throws.
- A pattern containing tokens is compiled with `Podcast.DescriptionFlags` (`IgnoreCase | Singleline`).

## Token-free patterns

Patterns without tokens are compiled with `Podcast.DescriptionFlags` (`IgnoreCase | Singleline`), including
the YouTube episode enricher. A token-free pattern can still be compiled with other options through the
`tokenFreeOptions` parameter, and a pattern that contains tokens always uses `IgnoreCase | Singleline`.

## Match timeout

Every description regex is compiled with `DescriptionRegexTokens.MatchTimeout` (2 seconds). If a match times out
(catastrophic backtracking) it is treated as no match and the description is left unchanged, instead of the
exception failing indexing/publishing.

## Validation

The Api (`POST podcast`) validates a submitted `descriptionRegex` after expanding the tokens with sample values,
so a pattern containing tokens is accepted when the rest of it is a valid regex. An invalid pattern is rejected
with `400 Bad Request` and the body `{"error":"Invalid description-regex: <parser message>"}`
(`ApiErrorResponse`); the podcast is not saved. A blank value clears the regex.

## Discovery (#1831)

A podcast's `DescriptionRegex` is also applied on discovery, using the same `DescriptionRegexTokens.Create`
(tokens expanded per result, 2s timeout):

- **Display.** The discovery curation and submission responses (`GET Discovery`, `GET DiscoverySubmissions/{id}`)
  return `episodeDescription` trimmed to the regex's `body` group when a matched podcast has a `DescriptionRegex`
  (the first matched podcast, in the result's `MatchingPodcastIds` order, whose regex matches). With no regex, no
  match, an invalid pattern or a timeout the full stored description is returned. This is a query: the stored
  `DiscoveryResult.Description` is never changed (`DiscoveryDescriptionRegex`).
- **Subject matching.** When a discovery result is built (`EnrichedEpisodeResultAdapter`), the first matched podcast
  with a `DescriptionRegex` supplies it (and its name) as `SubjectEnrichmentOptions`, so subjects are matched
  against the trimmed description rather than promo boilerplate, with the same fallback to the full description.

Catalogue parents (news organisations, TV shows) are not covered.
