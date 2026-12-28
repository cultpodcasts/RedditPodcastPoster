# Episode language semantics (HARD)

Authoritative product rules for `Episode.Language` / Cosmos `lang` / search `Lang`.
Implementation: [`EpisodeLanguageResolution`](../Class-Libraries/RedditPodcastPoster.Models/Episodes/EpisodeLanguageResolution.cs).

Business-rule tests under `BusinessRules/**` encode these conventions. Failing them means search / enrichment / podcast-default integrity is broken.

---

## Storage

| Intent | Cosmos `Episode.lang` | Notes |
|--------|----------------------|--------|
| English | **`null`** | UI English → POST `lang: ""` → `NormaliseEpisodeLanguage` → null. Do **not** persist `"en"` under current product rules. |
| Non-English | Explicit ISO code (`fil`, `es`, …) | |
| Podcast default | `Podcast.Language` | English default is also null. |

Denormalised `publisherLanguage` on the episode may still be `"fil"` while `lang` is null (English override). Never use `publisherLanguage` as a substitute for `lang` at read time.

### UI / API path (English)

1. Episode picker: key `unset`, label `English`
2. Change body: `{ "lang": "" }`
3. Worker proxies unchanged
4. `NormaliseEpisodeLanguage`: empty / `en` / `en-*` → **null**

---

## Read-time resolution (HARD)

```csharp
// CORRECT — episode present: null means English
var language = EpisodeLanguageResolution.ForRead(podcast, episode);

// FORBIDDEN
var language = episode.Language ?? podcast.Language;
```

| Situation | Use |
|-----------|-----|
| Episode document present | `Episode.Language` only (`null` = English) |
| No episode (podcast-only path) | `Podcast.Language` |

---

## Podcast API default-language change (HARD)

When `POST`/`PUT` podcast update includes `language`, after save the API propagates to episodes via `ApplyPodcastDefaultLanguageChange` — **not** `InheritLanguageFromPodcastIfUnset`.

**Rule:** update only episodes that still **follow the previous podcast default**. Null is English, not “unset”.

| Previous podcast default | Episode follows default if… | On change to new default |
|--------------------------|-----------------------------|---------------------------|
| English (`null`) | `episode.lang` is English (`null`) | → new default (null if new is English) |
| `"fil"` | `episode.lang == "fil"` | → new default |
| `"fil"` | `episode.lang` is **null** (English override) | **unchanged** |
| any | `episode.lang` is some other code | **unchanged** |

```csharp
// CORRECT
episode.ApplyPodcastDefaultLanguageChange(previousPodcastLanguage, newPodcastLanguage);

// FORBIDDEN on podcast language change — treats English (null) as unset
episode.SetPodcastProperties(podcast, inheritLanguageIfUnset: true);
```

Capture `previousPodcastLanguage` **before** applying the podcast change request.

### New episode create / merge (different path)

`InheritLanguageFromPodcastIfUnset` remains valid for **brand-new** episodes (create/URL submit): a fresh episode starts with null before inherit, then receives the current show default. That is not a podcast-default *change* and must not be confused with API propagation.

---

## Search

- Push mapper / Cosmos SQL: episode `lang` only (never `lang ?? publisherLanguage`).
- Subject English filter: `(lang eq null or lang eq 'en')` — practically null.
- English episodes of non-English podcasts are in the English subject bucket when `lang` is null.

---

## Call sites

| Area | Rule |
|------|------|
| `SubjectEnrichmentOptionsFactory` | `ForRead` |
| Spotify/Apple `Create(Podcast, Episode)` | `ForEpisode` |
| Search `ToEpisodeSearchRecord` | `ForEpisode` |
| `PodcastUpdateService` language prop | `ApplyPodcastDefaultLanguageChange(previous, new)` |
| New episode create | `InheritLanguageFromPodcastIfUnset` OK |
| Bluesky / DTO / title sanitiser | episode lang only |

---

## Language names on Linux (ICU gap)

Language names and codes come from `NeutralCultureLanguageLookup` (.NET neutral `CultureInfo`). Production is Azure Functions Flex Consumption on Linux, whose ICU data (Ubuntu 24.04, libicu 74.2 checked) has **no** neutral culture for `ss` (siSwati), `nr`, `st`, `tn`, `ts`, `ve` or `nso`; Windows has all seven, so a Windows-only test run hides the gap (#1793 / #1796).

`FallbackLanguages` supplies those seven, merged **only for a code the platform did not supply**, so on Windows the stored names and `TryResolveByCode` are unchanged and a future ICU with the code takes over. The extra spellings below are added on every host (they also resolve on Windows and add `ListAll` rows there). Names are Windows' own `EnglishName`; ISO 639-3 reference names and a few endonyms (Swati, Swazi, Siswati, Southern Sotho, Tswana, Tsonga, Northern Sotho, Pedi, Tshivenda ...; never a name another culture already owns, e.g. isiNdebele is North Ndebele `nd`) are accepted as extra spellings. `CatalogueLanguageDetector` reuses the lookup for names and has function words for `ss`, `nr`, `st`, `tn`, `ts`, `ve` and `nso`. Do not add other languages here without a ticket and a source for the name and codes. Tests inject the platform culture list via `NeutralCultureLanguageIndex`, so the rules hold on any host; run them on Linux too.

---

## Adding a detector word list

`CatalogueLanguageDetector.LatinWords` maps a language code to 10-13 function words. The detector names a language only with at least 3 hits, 2 distinct matched words and 2 more hits than the runner-up, so a list that shares most words with a related language can never win (#1797, from #1793 / #1796). Checklist for a new list:

1. **The words come from a native or fluent reader.** Never write, guess or "recall" words for a language nobody on the team reads. An agent may not supply them from memory: ask Jon or a reader for the list, and record who in the review entry below. (Two exceptions, by Jon's explicit instruction: the `da` and `no` lists on #1815, and the lists derived from real text on #1797, see below.)
2. **Size and shape**: 10-13 entries; each lowercase, one run of letters of two or more characters (the detector splits on every non-letter and drops one-letter tokens), no empty, whitespace or repeated entries.
3. **Choose words the related languages do not use.** The list needs at least 2 words that no other registered list holds (this follows from the margin rule) and, as conservative engineering thresholds for 10-13 word lists rather than consequences of that rule, at least 2 words each sibling lacks. A list flagged for native review may share at most 2 words with any one other list (the siSwati list shares none; that is the precedent). Zulu and Xhosa style overlap is the reason: shared words give both languages the same hits and the margin rule returns no language. **The harness compares only against registered lists**: `zu`, `xh` and other unregistered neighbours are never compared, so ask the reader whether the words are shared with Zulu, Xhosa and the neighbouring languages.
4. **Flag it.** Add `["xx"] = WordListReview.Pending("<issue or PR>")` to `CatalogueLanguageWordListReviews.ByCode` (in the test project, `WordListReviews.cs`: nothing in production reads it), and add the code to the pending list below. A list is marked reviewed only with `WordListReview.ReviewedBy(reviewerName, date, reference)`: a name and a date are required, and the code cannot build a review without them. When the reader confirms, change the entry and remove the code from the pending list below, in the same PR.
5. **Run the harness**: `dotnet test Class-Libraries/RedditPodcastPoster.UrlSubmission.Tests --filter "FullyQualifiedName~CatalogueLanguage"`. The word-data guards are `CatalogueLanguageWordListRegistryRules` (size, shape, unique-word, subset and overlap thresholds for every registered list, plus the shared-word report for every pair in the test output) and, in `CatalogueLanguageConfusionRules`, the shared-words-alone-are-ambiguous and unique-words-name-their-language tests. The first confusion test (a language's own words never name another language) only guards the detector's margin logic and cannot fail because of a word list. All run over the registry, so a new list is covered with no test edits.
6. **Add language-specific tests** next to `CatalogueLanguageSwatiRules`: a sentence in the language names it, and a sentence in each related language does not. Use real text only from a reader.
7. **Do not weaken the harness for a new list.** The only exemptions are existing lists, each pinned to its measured state: `es` (15) and `fr` (14) predate the 10-13 bound and work fine, the `da`/`no` exemptions were removed by #1815.

### Word lists pending native review

A language listed here has a word list that no native or fluent reader has confirmed. `CatalogueLanguageWordListReviewRules` fails if this list and `CatalogueLanguageWordListReviews` disagree.

- `ss` (siSwati): twelve words written in #1796 / PR #1799 without a siSwati reader; no review has taken place.
- `nr` (South Ndebele): derived from Wikipedia text for #1797; no review has taken place.
- `st` (Sesotho): derived from Wikipedia text for #1797; no review has taken place.
- `tn` (Setswana): derived from Wikipedia text for #1797; no review has taken place.
- `ts` (Xitsonga): derived from Wikipedia text for #1797; no review has taken place.
- `ve` (Tshivenda): derived from Wikipedia text for #1797; no review has taken place.
- `nso` (Northern Sotho): derived from Wikipedia text for #1797; no review has taken place.

Lists registered before the review rule (`af cs cy da de en es fi fil fr hu id is it ms nl no pl pt ro sk sv sw tr vi`) have no reviewer recorded and none is claimed.

`da` and `no` (Norwegian Bokmål) were rewritten in #1815 by an agent on Jon's instruction, **not reviewed by a native speaker** (a review is welcome). Rule: a word spelled the same in both languages is in both lists or in neither (`og ikke på til`); every other word is one only one language uses (Danish `af hvad noget nogen havde måske lidt gør uden`; Norwegian `hva noe noen mye hadde kanskje litt gjør etter`). Left out: `at en det som for med den har` (shared, or Swedish collisions), `av efter mig dig nu blir mot ut` (Swedish also uses them), `meg` (Hungarian), `meget nå bare` (used in both), `bliver` (not certain Bokmål avoids it). They stay in the grandfathered set because the flagged-list ceiling of 2 shared words does not fit two sibling languages that share four spellings.

The lists for `nr`, `st`, `tn`, `ts`, `ve` and `nso` (#1797) are pending too. On Jon's instruction (24 Dec 2026) an agent derived them from real text, **not reviewed by a native speaker**:

- Source: the article text of each language's Wikipedia (`<code>.wikipedia.org`, CC BY-SA 4.0), counted on 26 Dec 2026: nr 506 articles, st 807, tn 829, ts 818, ve 525, nso 812. Only word counts were kept. `ss`, `zu` and `xh` were counted the same way for comparison.
- Selection: frequent words that the other languages' text hardly uses, picked by the agent as likely grammatical words. That judgement is the part a reader should check.
- Recall is low on purpose. On about 60-word excerpts of random articles the right code was named for roughly a third (nr, ts, ve) or fewer (st, nso), and none for tn in that sample; no excerpt in nr, st, tn, ts, ve, nso, ss, zu or xh was named as one of these six wrongly.
- Sesotho, Setswana and some Xitsonga and Tshivenda text can still be named `sw` or `fr`, because those older lists hold shared particles (`ya`, `wa`, `kwa`, `le`, `la`, `na`). These lists do not change that.

---

## Tests (integrity)

- `EpisodeLanguageResolutionRules` — read anti-coalesce; `FollowsPodcastDefault` / default-change matrix
- `EpisodePodcastLanguagePropagationRules` — episode method + previous-default matching
- `PodcastUpdateServiceLanguageInheritanceTests` — API: fil→es moves fil episodes, leaves English null; null→fil moves English-default episodes; clear to English moves previous-default to null
- Enrichment / search / finder rules — null episode lang ≠ podcast lang at read time

See also website `subject-language-filter.ts` and `language-options.util.ts`.
