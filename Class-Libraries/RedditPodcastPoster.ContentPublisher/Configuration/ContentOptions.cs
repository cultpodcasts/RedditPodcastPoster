namespace RedditPodcastPoster.ContentPublisher.Configuration;

public class ContentOptions
{
    public const string DefaultSitemapKeyPrefix = "sitemap";
    public const string DefaultSitemapSiteOrigin = "https://cultpodcasts.com";

    public required string BucketName { get; set; }
    public required string HomepageKey { get; set; }
    public required string PreProcessedHomepageKey { get; set; }
    public required string SubjectsKey { get; set; }
    public required string PeopleKey { get; set; }
    public required string FlairsKey { get; set; }
    public required string LanguagesKey { get; set; }
    public required string DiscoveryInfoKey { get; set; }
    public required string SearchSuggestionsKey { get; set; }

    /// <summary>R2 keys of the Discovery badge data (#2261). Defaulted like <see cref="SitemapKeyPrefix"/>.</summary>
    public string DiscoverySubmissionBadgesKey { get; set; } = "discovery-submission-badges";

    public string DiscoveryHoldBadgesKey { get; set; } = "discovery-hold-badges";

    /// <summary>R2 key of the pending-submissions badge data (#2331).</summary>
    public string PendingSubmissionBadgesKey { get; set; } = "pending-submission-badges";

    /// <summary>
    /// R2 key prefix (folder) of the hubs-only sitemap files in <see cref="BucketName"/>: <c>{prefix}/sitemap.xml</c>
    /// and <c>{prefix}/sitemap-hubs-{n}.xml</c> (#1771). Defaulted, not <c>required</c>, so a host with no <c>content:SitemapKeyPrefix</c>
    /// setting still starts. Stale-chunk deletion is scoped to this prefix, so it must not be blank.
    /// </summary>
    public string SitemapKeyPrefix { get; set; } = DefaultSitemapKeyPrefix;

    /// <summary>Absolute production site origin the sitemap URLs are built on (no trailing slash needed). Defaulted like <see cref="SitemapKeyPrefix"/>.</summary>
    public string SitemapSiteOrigin { get; set; } = DefaultSitemapSiteOrigin;
}
