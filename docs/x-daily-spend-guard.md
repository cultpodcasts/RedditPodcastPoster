# X daily spend guard (#1203)

Every X post this repo sends carries a URL (`TweetBuilder` appends the platform URL, or the short / site URL, and
throws `UntweetableException` when there is no link), so every post is billed at the Create-with-URL price
(0.20 dollars). Jon's decision (20 Dec 2026, option A): keep a URL on every post and put a hard daily spend cap in front
of it. Nothing about Reddit, Bluesky or other posting changes.

## Rule

- `twitter__DailyBudgetDollars` (default **2.00**, 0 to 20.00) and `twitter__UrlPostCostDollars` (default **0.20**, > 0)
  give the cap: `DailyUrlPostCap = floor(DailyBudgetDollars / UrlPostCostDollars)`; the default is 10 posts per UTC day.
  **Production sets the budget to 1.00** (`Infrastructure/functions.bicep`), so 5 posts per UTC day.
- The two together may allow at most **100** URL posts a day. Each range alone would let a mistyped price (0.02 for
  0.20) multiply the posts, each still billed at the real price. Posting hosts check this, with the two ranges, when
  they start (`TwitterOptionsValidator`), so app settings over the limit stop the host from starting.
- This is separate from `twitter__MaxPosts`, which is **per run**. A run still stops at `MaxPosts`; the day's total
  across all runs and Indexer instances stops at the daily cap.
- `Tweeter.TryTweet` reserves one slot for the current UTC day before each send (`IXDailyPostSpendStore.TryReserveAsync`).
  When the day is full it logs a Warning starting `X daily spend guard:` and stops the run; the candidate stays
  untweeted and is retried when the budget allows (the next UTC day).
- A slot is released when no billed post went out: `Failed`, `TooManyRequests`, `PaymentRequired`,
  `AuthenticationFailed`, `DuplicateForbidden`, `Untweetable`, or an exception. A post that is or may be live (`Sent`,
  `SentNotSaved`, `ServerError`, `Timeout`) keeps its slot, so the guard errs towards not overspending. A connection that
  fails after the request may have been sent (reset, cut-off or unexplained response) is reported as `Timeout`; only a
  failure that shows nothing was sent (name resolution, connection, TLS or proxy tunnel) releases the slot.
- If the store cannot be read or written, the run stops without posting (fail closed).

## Spread over the day (#2268)

Automatic posts (`Tweeter`, so the Indexer `Tweet` activity and the Poster console's untargeted `tweeter.Tweet` run) are
spread over the whole UTC day. With `N = DailyUrlPostCap`, the day is cut into N windows of 24 / N hours. An automatic
post is due when it is in a later window than the previous automatic post and at least half a window after it
(`XPostSpacing`). With the hourly run and N = 5 that is 00:03, 05:03, 10:03, 15:03 and 20:03.

- A window with nothing to post is lost. It is never made up by posting twice later.
- A run that is not due logs a Warning starting `X post spacing:` and posts nothing. Heroes wait too.
- The claim is released with the daily slot when no billed post went out, so a failed or skipped item does not use up
  the window.
- Manual posts do not move the next automatic post, because they are not recorded (see below).
- `lastAutomaticPostUtc` and `previousAutomaticPostUtc` are fields of the `XDailyPostSpend` document; they survive the
  day rolling over. The claim uses the same etag rule as the count, and an unreadable store stops the run.
- `MaxPosts` above 1 does not make a run post more than once: the next post is not yet due.

## Storage and concurrency

`XDailyPostSpend` is a singleton in the existing `LookUps` container (partition = its own id, `ModelType.XDailyPostSpend`),
holding `{ day: "yyyy-MM-dd", posts }`. No new container. The day rolls by overwriting `day` and restarting the
count, so the document never grows; it is operational state, not a backup artefact. Every change is a read followed by a
`ReplaceItemAsync` with `IfMatchEtag`: a run that loses the race re-reads and sees the cap reached, so concurrent runs
cannot both take the last slot. After 5 lost races the reservation is refused (fail closed). A failed release leaves
the slot counted (over-counts, the safe direction). The day is the UTC date from `TimeProvider`.

## Tuning

Set `twitter__DailyBudgetDollars` / `twitter__UrlPostCostDollars` as Function app settings (they bind to the `twitter`
section like `twitter__MaxPosts`). `Infrastructure/functions.bicep` sets `twitter__DailyBudgetDollars` to `1.00` (5 posts
at 0.20 dollars) for production, from the next provision run; the code default stays 2.00. Also set the spend cap in the X developer console.

## Hero reserve (#1993)

`twitter__HeroReserveSlots` (default 0) keeps the last K of the day's slots for hero items: non-heroes reserve against `cap - K`. It adds no stored counter; `XDailyPostSpend` is unchanged. See [budgeted-x-posting.md](budgeted-x-posting.md#s6-hero-reserve-1993).

## Manual posts are not counted (D6, #1992)

Only Tweeter.TryTweet reserves a slot. Two manual paths post through ITweetPoster.PostTweet directly and are **not** counted: the Api curator publish with the Tweet flag (EpisodePublishService) and the Poster console's targeted tweets (PostProcessor.TweetEpisode). They are never refused for budget and do not shrink the automatic cap, so true daily spend can exceed the budget by 0.20 dollars per manual post; the X console spend cap is the backstop. Counting them is a follow-on ticket. Detail: [budgeted-x-posting.md](budgeted-x-posting.md) section 6.

## Warning when X refuses (#2217)

`functions.bicep` emails the alerts action group when X refuses a post because credits have run out or the account is usage-capped. It looks every hour for the `X credits depleted` log line, which the scheduled run and a manual post both write. One message covers an episode of refusal: the alert stays fired while the line keeps appearing in the last 6 hours, then resolves (with a "resolved" message) and can fire again. It cannot see anything while the workspace is at its daily cap ([appinsights-daily-cap.md](appinsights-daily-cap.md)).

## Not here

Choosing which items use the day's posts (a ranked daily list / top N) is a separate design ticket (#1947).
