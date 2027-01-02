namespace CosmosDbDownloader;

/// <summary>
/// Backup classification of every Cosmos container configured in <c>CosmosDbSettings</c> (#1765): each
/// <c>*Container</c> setting is either downloadable (maps to a <see cref="DownloadContainerSelection"/> name) or
/// excluded with a reason. A business-rules test walks <c>CosmosDbSettings</c> by reflection so a newly configured
/// container that is in neither list fails the build instead of silently missing from backups.
/// </summary>
public static class CosmosContainerBackupCatalogue
{
    /// <summary>CosmosDbSettings property name to the downloader's canonical container name.</summary>
    public static readonly IReadOnlyDictionary<string, string> Downloadable =
        new Dictionary<string, string>
        {
            ["PodcastsContainer"] = DownloadContainerSelection.PodcastsName,
            ["EpisodesContainer"] = DownloadContainerSelection.EpisodesName,
            ["TvShowsContainer"] = DownloadContainerSelection.TvShowsName,
            ["TvShowEpisodesContainer"] = DownloadContainerSelection.TvShowEpisodesName,
            ["FilmsContainer"] = DownloadContainerSelection.FilmsName,
            ["NewsOrganisationsContainer"] = DownloadContainerSelection.NewsOrganisationsName,
            ["NewsShowsContainer"] = DownloadContainerSelection.NewsShowsName,
            ["NewsPodcastsContainer"] = DownloadContainerSelection.NewsPodcastsName,
            ["NewsReportsContainer"] = DownloadContainerSelection.NewsReportsName,
            ["SubjectsContainer"] = DownloadContainerSelection.SubjectsName,
            ["PeopleContainer"] = DownloadContainerSelection.PeopleName,
            ["DiscoveryContainer"] = DownloadContainerSelection.DiscoveryName,
            ["DiscoverySubmissionsContainer"] = DownloadContainerSelection.DiscoverySubmissionsName,
            ["LookUpsContainer"] = DownloadContainerSelection.LookUpsName,
            ["FileKeyClaimsContainer"] = DownloadContainerSelection.FileKeyClaimsName,
            ["TitleCasingRulesContainer"] = DownloadContainerSelection.TitleCasingName,
            ["PushSubscriptionsContainer"] = DownloadContainerSelection.PushSubscriptionsName,
            ["StagedSubmissionsContainer"] = DownloadContainerSelection.StagedSubmissionsName,
            ["ParentMergeBackupsContainer"] = DownloadContainerSelection.ParentMergeBackupsName,
            ["LateUploadHoldsContainer"] = DownloadContainerSelection.LateUploadHoldsName
        };

    /// <summary>CosmosDbSettings property name to why the container is deliberately not backed up.</summary>
    public static readonly IReadOnlyDictionary<string, string> Excluded =
        new Dictionary<string, string>
        {
            ["ActivitiesContainer"] =
                "Activity: run bookings (bookActivity stored procedure) whose items carry a 2 day (initiate) or " +
                "7 day (complete) ttl; an operational run log, not a durable record.",
            ["EpisodeLookupMissesContainer"] =
                "EpisodeLookupMisses: index-miss cache (#1558); it is rebuilt by indexing.",
            ["ParentKindTransferJobsContainer"] =
                "ParentKindTransferJobs: curator job status with a 7 day per-item ttl (#1665).",
            ["BacklogConfirmJobsContainer"] =
                "BacklogConfirmJobs: backlog-confirm job status with a 7 day per-item ttl (#1668); resumable " +
                "operational state, the episodes it saves are backed up with the catalogue.",
            ["DiscoveryIdentityHoldsContainer"] =
                "DiscoveryIdentityHolds: open ambiguous shared-channel discovery holds with a 30 day (open) or 7 day " +
                "(finished) per-item ttl (#1703); the curator's choice, once applied, is the episode in the catalogue.",
            ["ParentMergeJobsContainer"] =
                "ParentMergeJobs: merge job status with a 7 day per-item ttl (#1921); the saved rows are backed up.",
            ["IndexPreviewHandoffsContainer"] =
                "IndexPreviewHandoffs: ephemeral backlog-index preview hand-off with a 10 minute ttl (#1656).",
            ["StagedSubmissionClaimsContainer"] =
                "StagedSubmissionClaims: 120 second per-URL claim leases released after staging (#1698); " +
                "excluded by design."
        };
}
