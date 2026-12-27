using RedditPodcastPoster.Models.Cosmos;
using RedditPodcastPoster.Models.Subjects;
using RedditPodcastPoster.Models.Discovery;
using RedditPodcastPoster.Models.Languages;
using RedditPodcastPoster.Models.YouTubeQuota;
using RedditPodcastPoster.Models.HomePage;
using RedditPodcastPoster.Models.Thumbnails;

namespace RedditPodcastPoster.Persistence.Abstractions.Repositories;

public interface ILookupRepository
{
    Task<EliminationTerms?> GetEliminationTerms();
    Task<DiscoveryScheduleConfig?> GetDiscoveryScheduleConfig();
    Task<SupportedLanguagesConfig?> GetSupportedLanguagesConfig();
    Task<TKnownTerms?> GetKnownTerms<TKnownTerms>() where TKnownTerms : CosmosSelector;
    Task SaveEliminationTerms(EliminationTerms eliminationTerms);

    /// <summary>Reads the elimination-terms document with its ETag (null terms and null ETag when it does not exist yet).</summary>
    Task<(EliminationTerms? Terms, string? ETag)> GetEliminationTermsWithETag();

    /// <summary>
    /// Optimistic-concurrency write: creates the document when <paramref name="etag"/> is null, otherwise replaces it
    /// only if the ETag still matches. Returns false when another writer won.
    /// </summary>
    Task<bool> TrySaveEliminationTerms(EliminationTerms eliminationTerms, string? etag);
    Task SaveDiscoveryScheduleConfig(DiscoveryScheduleConfig config);
    Task SaveSupportedLanguagesConfig(SupportedLanguagesConfig config);
    Task SaveKnownTerms<TKnownTerms>(TKnownTerms knownTerms) where TKnownTerms : CosmosSelector;
    Task<HomePageCache?> GetHomePageCache();
    Task SaveHomePageCache(HomePageCache homePageCache);
    Task IncrementHomePageActiveEpisodeCount(int delta);
    Task SaveYouTubeQuotaReport(YouTubeQuotaReport report);
    Task<YouTubeQuotaReport?> GetYouTubeQuotaReport();
    Task<YouTubeIndexerKeyState?> GetYouTubeIndexerKeyState();
    Task SaveYouTubeIndexerKeyState(YouTubeIndexerKeyState state);
    Task<YouTubeQuotaUsageState?> GetYouTubeQuotaUsageState();
    Task SaveYouTubeQuotaUsageState(YouTubeQuotaUsageState state);
    Task<YouTubeThumbnailRecheckCursor?> GetYouTubeThumbnailRecheckCursor();
    Task SaveYouTubeThumbnailRecheckCursor(YouTubeThumbnailRecheckCursor cursor);
}
