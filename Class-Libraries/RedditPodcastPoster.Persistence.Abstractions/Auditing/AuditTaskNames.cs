namespace RedditPodcastPoster.Persistence.Abstractions.Auditing;

/// <summary>The closed set of system task names an audit record can carry (#1937, decision D11).</summary>
public static class AuditTaskNames
{
    public const string IndexerEnrichment = nameof(IndexerEnrichment);
    public const string IndexerParentIndexing = nameof(IndexerParentIndexing);
    public const string IndexerPodcastMerge = nameof(IndexerPodcastMerge);
    public const string YouTubeThumbnailRecheck = nameof(YouTubeThumbnailRecheck);
    public const string YouTubeCategoriser = nameof(YouTubeCategoriser);
    public const string ParentMetadataRefresh = nameof(ParentMetadataRefresh);
    public const string SocialPostTweet = nameof(SocialPostTweet);
    public const string SocialPostBluesky = nameof(SocialPostBluesky);
    public const string SocialPostCatalogue = nameof(SocialPostCatalogue);
    public const string DiscoveryFunction = nameof(DiscoveryFunction);
    public const string ApiInternalJob = nameof(ApiInternalJob);
    public const string McpCuratorData = nameof(McpCuratorData);

    // Console tools, by project name.
    public const string AddAudioPodcast = nameof(AddAudioPodcast);
    public const string AddSubjectToSearchMatches = nameof(AddSubjectToSearchMatches);
    public const string AddYouTubeChannelAsPodcast = nameof(AddYouTubeChannelAsPodcast);
    public const string CategorisePodcastEpisodes = nameof(CategorisePodcastEpisodes);
    public const string CosmosDbDownloader = nameof(CosmosDbDownloader);
    public const string CosmosDbUploader = nameof(CosmosDbUploader);
    public const string CreateSearchIndex = nameof(CreateSearchIndex);
    public const string CultPodcastsDatabasePublisher = nameof(CultPodcastsDatabasePublisher);
    public const string D1SearchReconcile = nameof(D1SearchReconcile);
    public const string DeleteSearchDocument = nameof(DeleteSearchDocument);
    public const string Discover = nameof(Discover);
    public const string DiscoveryScoreBackfill = nameof(DiscoveryScoreBackfill);
    public const string DiscoveryTrainingExport = nameof(DiscoveryTrainingExport);
    public const string DiscoveryTrainingTrain = nameof(DiscoveryTrainingTrain);
    public const string EnrichExistingEpisodes = nameof(EnrichExistingEpisodes);
    public const string EnrichPodcastWithImages = nameof(EnrichPodcastWithImages);
    public const string EnrichYouTubeOnlyPodcasts = nameof(EnrichYouTubeOnlyPodcasts);
    public const string EpisodeLanguageBackfill = nameof(EpisodeLanguageBackfill);
    public const string EpisodeLanguageRedetectApply = nameof(EpisodeLanguageRedetectApply);
    public const string EpisodeLanguageRedetectReport = nameof(EpisodeLanguageRedetectReport);
    public const string EpisodeServiceBackfill = nameof(EpisodeServiceBackfill);
    public const string FilmSearchPusher = nameof(FilmSearchPusher);
    public const string FindDuplicateEpisodes = nameof(FindDuplicateEpisodes);
    public const string HydrateEpisodePodcastProjections = nameof(HydrateEpisodePodcastProjections);
    public const string IndexConsole = nameof(IndexConsole);
    public const string KVWriter = nameof(KVWriter);
    public const string LatePublicationReplay = nameof(LatePublicationReplay);
    public const string MergeTvShows = nameof(MergeTvShows);
    public const string MigrateConfig = nameof(MigrateConfig);
    public const string MigrateLanguageIgnoredSubjects = nameof(MigrateLanguageIgnoredSubjects);
    public const string Poster = nameof(Poster);
    public const string PublishR2 = nameof(PublishR2);
    public const string RemoveEpisodes = nameof(RemoveEpisodes);
    public const string RemovedContentReport = nameof(RemovedContentReport);
    public const string SeedSupportedLanguages = nameof(SeedSupportedLanguages);
    public const string SeedTitleCasingRules = nameof(SeedTitleCasingRules);
    public const string StoredHashtagAudit = nameof(StoredHashtagAudit);
    public const string SubmitUrl = nameof(SubmitUrl);
    public const string ThrowawayConsole = nameof(ThrowawayConsole);
    public const string TvShowEpisodeLinks = nameof(TvShowEpisodeLinks);
    public const string TvShowEpisodeListDiff = nameof(TvShowEpisodeListDiff);
    public const string UnusableFileKeyAudit = nameof(UnusableFileKeyAudit);
    public const string XOAuth2Authorize = nameof(XOAuth2Authorize);
    public const string XOAuth2TokenExchange = nameof(XOAuth2TokenExchange);
    public const string ContractExporter = nameof(ContractExporter);

    /// <summary>
    /// The task a host writes as when nothing narrower is set, by its assembly name. The Indexer has none: each of its
    /// functions sets its own, so a function that does not is seen as unattributed.
    /// </summary>
    private static readonly Dictionary<string, string> ByHost = new(StringComparer.Ordinal)
    {
        ["Api"] = ApiInternalJob,
        ["Discovery"] = DiscoveryFunction,
        ["AddAudioPodcast"] = AddAudioPodcast,
        ["AddSubjectToSearchMatches"] = AddSubjectToSearchMatches,
        ["AddYouTubeChannelAsPodcast"] = AddYouTubeChannelAsPodcast,
        ["CategorisePodcastEpisodes"] = CategorisePodcastEpisodes,
        ["CosmosDbDownloader"] = CosmosDbDownloader,
        ["CosmosDbUploader"] = CosmosDbUploader,
        ["CreateSearchIndex"] = CreateSearchIndex,
        ["CultPodcasts.DatabasePublisher"] = CultPodcastsDatabasePublisher,
        ["D1SearchReconcile"] = D1SearchReconcile,
        ["DeleteSearchDocument"] = DeleteSearchDocument,
        ["Discover"] = Discover,
        ["DiscoveryScoreBackfill"] = DiscoveryScoreBackfill,
        ["DiscoveryTrainingExport"] = DiscoveryTrainingExport,
        ["DiscoveryTrainingTrain"] = DiscoveryTrainingTrain,
        ["EnrichExistingEpisodesFromPodcastServices"] = EnrichExistingEpisodes,
        ["EnrichPodcastWithImages"] = EnrichPodcastWithImages,
        ["EnrichYouTubeOnlyPodcasts"] = EnrichYouTubeOnlyPodcasts,
        ["EpisodeLanguageBackfill"] = EpisodeLanguageBackfill,
        ["EpisodeLanguageRedetectApply"] = EpisodeLanguageRedetectApply,
        ["EpisodeLanguageRedetectReport"] = EpisodeLanguageRedetectReport,
        ["EpisodeServiceBackfill"] = EpisodeServiceBackfill,
        ["FilmSearchPusher"] = FilmSearchPusher,
        ["FindDuplicateEpisodes"] = FindDuplicateEpisodes,
        ["HydrateEpisodePodcastProjections"] = HydrateEpisodePodcastProjections,
        ["Index"] = IndexConsole,
        ["KVWriter"] = KVWriter,
        ["LatePublicationReplay"] = LatePublicationReplay,
        ["MergeTvShows"] = MergeTvShows,
        ["MigrateConfig"] = MigrateConfig,
        ["MigrateLanguageIgnoredSubjects"] = MigrateLanguageIgnoredSubjects,
        ["Poster"] = Poster,
        ["PublishR2"] = PublishR2,
        ["RemoveEpisodes"] = RemoveEpisodes,
        ["RemovedContentReport"] = RemovedContentReport,
        ["SeedSupportedLanguages"] = SeedSupportedLanguages,
        ["SeedTitleCasingRules"] = SeedTitleCasingRules,
        ["StoredHashtagAudit"] = StoredHashtagAudit,
        ["SubmitUrl"] = SubmitUrl,
        ["ThrowawayConsole"] = ThrowawayConsole,
        ["TvShowEpisodeLinks"] = TvShowEpisodeLinks,
        ["TvShowEpisodeListDiff"] = TvShowEpisodeListDiff,
        ["UnusableFileKeyAudit"] = UnusableFileKeyAudit,
        ["XOAuth2Authorize"] = XOAuth2Authorize,
        ["XOAuth2TokenExchange"] = XOAuth2TokenExchange,
        ["ContractExporter"] = ContractExporter,
    };

    public static string? ForHost(string? assemblyName) =>
        assemblyName is not null && ByHost.TryGetValue(assemblyName, out var task) ? task : null;
}
