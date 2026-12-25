namespace RedditPodcastPoster.Twitter.Configuration;

public class TwitterOptions
{
    /// <summary>Configuration section bound by <c>AddXOAuth2TokenServices</c> / posting hosts.</summary>
    public const string SectionName = "twitter";

    /// <summary>
    /// Which credentials sign X API requests. <see cref="TwitterAuthMode.OAuth1"/> (the default) keeps the
    /// OAuth 1.0a keys below; <see cref="TwitterAuthMode.OAuth2"/> sends the OAuth 2.0 user-context bearer token
    /// saved in LookUps by XOAuth2TokenExchange or XOAuth2Authorize. X stops accepting OAuth 1.0a on 1 Jan 2027.
    /// After that date only XOAuth2Authorize (PKCE) can replace a refused refresh token.
    /// </summary>
    public TwitterAuthMode AuthMode { get; set; } = TwitterAuthMode.OAuth1;

    /// <summary>OAuth 1.0a API key. Also used once by the token exchange. Remove after the OAuth 2.0 cut-over.</summary>
    public string? ConsumerKey { get; set; }
    /// <summary>OAuth 1.0a API key secret. Remove after the OAuth 2.0 cut-over.</summary>
    public string? ConsumerSecret { get; set; }
    /// <summary>OAuth 1.0a access token; the token exchange trades it for an OAuth 2.0 pair.</summary>
    public string? AccessToken { get; set; }
    /// <summary>OAuth 1.0a access token secret; sent with the token exchange.</summary>
    public string? AccessTokenSecret { get; set; }

    /// <summary>OAuth 2.0 Client ID (confidential client) from the X Developer Console.</summary>
    public string? OAuth2ClientId { get; set; }
    /// <summary>OAuth 2.0 Client Secret (confidential client) from the X Developer Console.</summary>
    public string? OAuth2ClientSecret { get; set; }

    /// <summary>X API host. Defaults to <c>https://api.x.com</c>.</summary>
    public Uri ApiBaseAddress { get; set; } = new("https://api.x.com/");

    /// <summary>Per-request timeout for X API and token calls, in seconds.</summary>
    public int RequestTimeoutSeconds { get; set; } = 15;

    public string? HashTag { get; set; }
    public bool WithEpisodeUrl { get; set; }
    /// <summary>
    /// When true and shortener KV has a share image, posts use only the short URL
    /// (no platform link). Default false — ship dark until SEO/social rollout is ready.
    /// </summary>
    public bool ShortUrlOnlyWhenShareImage { get; set; }
    public long TwitterId { get; set; }

    /// <summary>
    /// Inclusive upper bound for <see cref="MaxPosts"/>. A typo such as 20 or 200 must not pass
    /// validation, because X bills per post.
    /// </summary>
    public const int MaxPostsLimit = 10;

    /// <summary>
    /// Inclusive upper bound for <see cref="MaxFailures"/>.
    /// </summary>
    public const int MaxFailuresLimit = 20;

    /// <summary>
    /// Maximum tweets sent in one run. Podcast episodes and TV, news and film items are ranked together
    /// for X (see <c>XPostRanker</c>). Defaults to 1, which is the historical one-tweet-per-run cadence.
    /// Must be between 1 and <see cref="MaxPostsLimit"/> inclusive. Production Functions set this
    /// with <c>twitter__MaxPosts</c>.
    /// </summary>
    public int MaxPosts { get; set; } = 1;

    /// <summary>
    /// Maximum unsuccessful posts in one run before the run stops. Run-wide X refusals
    /// (rate limit, depleted credits, rejected credentials) stop the run immediately and
    /// do not use this budget. Untweetable and DuplicateForbidden results are skips, not
    /// failures: those documents are already resolved and do not spend this budget. Defaults to 5,
    /// matching Bluesky. Must be between 1 and <see cref="MaxFailuresLimit"/> inclusive.
    /// </summary>
    public int MaxFailures { get; set; } = 5;

    /// <summary>
    /// Dollars per UTC day the X daily spend guard allows for URL posts (#1203). Default 2.00, which is
    /// <see cref="DailyUrlPostCap"/> = 10 posts at <see cref="UrlPostCostDollars"/>. Production Functions set this
    /// with <c>twitter__DailyBudgetDollars</c>. Counts per UTC day across all runs, unlike per-run <see cref="MaxPosts"/>.
    /// </summary>
    public decimal DailyBudgetDollars { get; set; } = 2.00m;

    /// <summary>
    /// What X charges for one Create post that carries a URL (every X post here does). Default 0.20.
    /// <c>twitter__UrlPostCostDollars</c>. Must be greater than 0.
    /// </summary>
    public decimal UrlPostCostDollars { get; set; } = 0.20m;

    /// <summary>
    /// Hero reserve K (#1993, docs/budgeted-x-posting.md D3b): of the day's <see cref="DailyUrlPostCap"/> slots, the last
    /// K may only be spent on hero items. A non-hero is refused once the day's count reaches
    /// <c>DailyUrlPostCap - K</c>; a hero may use any free slot. Default 0 (no reserve, identical to greedy posting).
    /// <c>twitter__HeroReserveSlots</c>. A negative value is treated as 0 with a Warning; a value at or above the cap
    /// leaves only heroes posting.
    /// </summary>
    public int HeroReserveSlots { get; set; }

    /// <summary>Inclusive upper bound for <see cref="DailyBudgetDollars"/>: a typo must not lift the guard.</summary>
    public const decimal DailyBudgetDollarsLimit = 20.00m;

    /// <summary>The most URL posts a day that the budget and price together may allow.</summary>
    public const int DailyUrlPostCapLimit = 100;

    /// <summary>URL posts allowed per UTC day: floor(<see cref="DailyBudgetDollars"/> / <see cref="UrlPostCostDollars"/>).</summary>
    public int DailyUrlPostCap =>
        UrlPostCostDollars > 0 ? (int)Math.Floor(DailyBudgetDollars / UrlPostCostDollars) : 0;
}

public enum TwitterAuthMode
{
    OAuth1 = 0,
    OAuth2 = 1
}
