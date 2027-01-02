using System.Text.Json.Serialization;

namespace RedditPodcastPoster.Models.Cosmos;

public enum ModelType
{
    [JsonPropertyName("podcast")]
    Podcast = 1,

    [JsonPropertyName("episode")]
    Episode = 2,

    [JsonPropertyName(nameof(EliminationTerms))]
    EliminationTerms = 3,

    [JsonPropertyName(nameof(RedditPost))]
    RedditPost = 4,

    [JsonPropertyName(nameof(KnownTerms))]
    KnownTerms = 5,

    [JsonPropertyName(nameof(TrainingData))]
    TrainingData = 6,

    [JsonPropertyName(nameof(Subject))]
    Subject = 7,

    [JsonPropertyName(nameof(Activity))]
    Activity = 8,

    [JsonPropertyName(nameof(Discovery))]
    Discovery = 9,

    [JsonPropertyName(nameof(PushSubscription))]
    PushSubscription = 10,

    [JsonPropertyName(nameof(HomePageCache))]
    HomePageCache = 11,

    [JsonPropertyName(nameof(YouTubeQuotaReport))]
    YouTubeQuotaReport = 12,

    [JsonPropertyName(nameof(YouTubeIndexerKeyState))]
    YouTubeIndexerKeyState = 13,

    [JsonPropertyName(nameof(YouTubeQuotaUsageState))]
    YouTubeQuotaUsageState = 14,

    [JsonPropertyName(nameof(Person))]
    Person = 15,

    [JsonPropertyName(nameof(DiscoveryScheduleConfig))]
    DiscoveryScheduleConfig = 16,

    [JsonPropertyName(nameof(SupportedLanguagesConfig))]
    SupportedLanguagesConfig = 17,

    [JsonPropertyName(nameof(LanguageTitleCasingRules))]
    LanguageTitleCasingRules = 18,

    [JsonPropertyName(nameof(Film))]
    Film = 19,

    [JsonPropertyName(nameof(TvShow))]
    TvShow = 20,

    [JsonPropertyName(nameof(TvShowEpisode))]
    TvShowEpisode = 21,

    [JsonPropertyName(nameof(NewsOrganisation))]
    NewsOrganisation = 22,

    [JsonPropertyName(nameof(NewsReport))]
    NewsReport = 23,

    [JsonPropertyName(nameof(DiscoverySubmission))]
    DiscoverySubmission = 24,

    [JsonPropertyName(nameof(YouTubeThumbnailRecheckCursor))]
    YouTubeThumbnailRecheckCursor = 25,

    [JsonPropertyName(nameof(FilmSearchPushWatermark))]
    FilmSearchPushWatermark = 26,

    [JsonPropertyName(nameof(ParentKindTransferLock))]
    ParentKindTransferLock = 27,

    [JsonPropertyName(nameof(XOAuth2TokenState))]
    XOAuth2TokenState = 28,

    [JsonPropertyName(nameof(ParentIndexingLock))]
    ParentIndexingLock = 29,

    [JsonPropertyName(nameof(ParentKindTransferJob))]
    ParentKindTransferJob = 30,

    [JsonPropertyName(nameof(FileKeyClaim))]
    FileKeyClaim = 31,

    [JsonPropertyName(nameof(XApiRateLimitState))]
    XApiRateLimitState = 32,

    [JsonPropertyName(nameof(FilmTrailerClaim))]
    FilmTrailerClaim = 33,

    [JsonPropertyName(nameof(D1SearchReconcileWatermark))]
    D1SearchReconcileWatermark = 34,

    [JsonPropertyName(nameof(TvShowTrailerClaim))]
    TvShowTrailerClaim = 35,

    [JsonPropertyName(nameof(EpisodeLookupMisses))]
    EpisodeLookupMisses = 36,

    [JsonPropertyName(nameof(NewsShow))]
    NewsShow = 37,

    [JsonPropertyName(nameof(IndexPreviewHandoff))]
    IndexPreviewHandoff = 38,

    [JsonPropertyName(nameof(IndexPreviewHandoffChunk))]
    IndexPreviewHandoffChunk = 39,

    [JsonPropertyName(nameof(StagedSubmission))]
    StagedSubmission = 40,

    [JsonPropertyName(nameof(D1SearchPushRetry))]
    D1SearchPushRetry = 41,

    [JsonPropertyName(nameof(BacklogConfirmJob))]
    BacklogConfirmJob = 42,

    [JsonPropertyName(nameof(DiscoveryIdentityHold))]
    DiscoveryIdentityHold = 43,

    [JsonPropertyName(nameof(XDailyPostSpend))]
    XDailyPostSpend = 44,

    [JsonPropertyName(nameof(XPostCuratorOrder))]
    XPostCuratorOrder = 45,

    [JsonPropertyName(nameof(ParentMergeJob))]
    ParentMergeJob = 46,

    [JsonPropertyName(nameof(ParentMergeBackup))]
    ParentMergeBackup = 47,

    [JsonPropertyName(nameof(ParentMergeLock))]
    ParentMergeLock = 48,

    [JsonPropertyName(nameof(NewsPodcast))]
    NewsPodcast = 49,

    [JsonPropertyName(nameof(LateUploadHold))]
    LateUploadHold = 50
}
