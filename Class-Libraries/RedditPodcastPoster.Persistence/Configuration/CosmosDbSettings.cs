namespace RedditPodcastPoster.Persistence.Configuration;

public class CosmosDbSettings
{
    public required string Endpoint { get; set; }
    public required string AuthKeyOrResourceToken { get; set; }
    public required string DatabaseId { get; set; }
    public required string PodcastsContainer { get; set; }
    public required string EpisodesContainer { get; set; }
    public required string TvShowsContainer { get; set; }
    public required string TvShowEpisodesContainer { get; set; }
    public required string FilmsContainer { get; set; }
    public required string NewsOrganisationsContainer { get; set; }
    public required string NewsShowsContainer { get; set; }
    public required string NewsReportsContainer { get; set; }
    public required string SubjectsContainer { get; set; }
    public required string PeopleContainer { get; set; }
    public required string ActivitiesContainer { get; set; }
    public required string DiscoveryContainer { get; set; }
    public required string DiscoverySubmissionsContainer { get; set; }
    public required string LookUpsContainer { get; set; }
    public required string FileKeyClaimsContainer { get; set; }
    public required string TitleCasingRulesContainer { get; set; }
    public required string PushSubscriptionsContainer { get; set; }
    public required string EpisodeLookupMissesContainer { get; set; }
    public required string ParentKindTransferJobsContainer { get; set; }
    public required string IndexPreviewHandoffsContainer { get; set; }

    /// <summary>
    /// Staged submits (#1211). Defaults to <see cref="DefaultStagedSubmissionsContainer"/>, unlike the required keys
    /// above, so this code can ship before the <c>cosmosdb__StagedSubmissionsContainer</c> app setting exists; nothing
    /// reads the container until <c>submitStaging:Enabled</c> is on (the CosmosDbDownloader backup skips it while missing).
    /// </summary>
    public string StagedSubmissionsContainer { get; set; } = DefaultStagedSubmissionsContainer;

    public const string DefaultStagedSubmissionsContainer = "StagedSubmissions";

    /// <summary>
    /// Short-lived per-URL claims that make staging a link atomic (#1698): a conditional create before the staged
    /// document is saved. Defaults like <see cref="StagedSubmissionsContainer"/>; kept out of backups, DatabasePublisher
    /// and search. Created by Bicep, never by the application.
    /// </summary>
    public string StagedSubmissionClaimsContainer { get; set; } = DefaultStagedSubmissionClaimsContainer;

    public const string DefaultStagedSubmissionClaimsContainer = "StagedSubmissionClaims";

    /// <summary>
    /// Durable status of the podcast backlog-confirm job (#1668): one document per podcast with a per-item 7-day
    /// <c>ttl</c>. Defaults like <see cref="StagedSubmissionsContainer"/> so the code can ship before the
    /// <c>cosmosdb__BacklogConfirmJobsContainer</c> app setting exists. Kept out of backups, DatabasePublisher and
    /// search. Created by Bicep, never by the application.
    /// </summary>
    public string BacklogConfirmJobsContainer { get; set; } = DefaultBacklogConfirmJobsContainer;

    public const string DefaultBacklogConfirmJobsContainer = "BacklogConfirmJobs";

    /// <summary>
    /// Durable discovery identity holds (#1703): one document per held discovery result (an ambiguous shared-channel
    /// YouTube video waiting for a curator to choose a podcast), with a per-item <c>ttl</c> (Open 30 days, finished
    /// 7 days). Defaults like <see cref="BacklogConfirmJobsContainer"/> so the code can ship before the
    /// <c>cosmosdb__DiscoveryIdentityHoldsContainer</c> app setting exists, but the container must be provisioned
    /// (Bicep) before ingest can record a hold. Kept out of backups, DatabasePublisher, PublishR2 and search.
    /// </summary>
    public string DiscoveryIdentityHoldsContainer { get; set; } = DefaultDiscoveryIdentityHoldsContainer;

    public const string DefaultDiscoveryIdentityHoldsContainer = "DiscoveryIdentityHolds";

    /// <summary>
    /// Late uploads held for a person (#2308). Defaults to <c>LateUploadHolds</c>; the container must be provisioned
    /// (Infrastructure/cosmos-db.bicep).
    /// </summary>
    public string LateUploadHoldsContainer { get; set; } = DefaultLateUploadHoldsContainer;

    public const string DefaultLateUploadHoldsContainer = "LateUploadHolds";

    /// <summary>
    /// Status of parent merges (#1921), one document per merge with a 7 day <c>ttl</c>. Defaults so the code can ship
    /// before the app setting exists. Kept out of backups, DatabasePublisher and search. Created by Bicep.
    /// </summary>
    public string ParentMergeJobsContainer { get; set; } = DefaultParentMergeJobsContainer;

    public const string DefaultParentMergeJobsContainer = "ParentMergeJobs";

    /// <summary>
    /// Rows saved before a parent merge writes (#1921), partitioned by merge id with a 90 day <c>ttl</c>. Defaults
    /// like <see cref="ParentMergeJobsContainer"/>. In backups; never in DatabasePublisher or search. Created by Bicep.
    /// </summary>
    public string ParentMergeBackupsContainer { get; set; } = DefaultParentMergeBackupsContainer;

    public const string DefaultParentMergeBackupsContainer = "ParentMergeBackups";

    /// <summary>
    /// News podcasts (ADR 0008). Defaults like <see cref="StagedSubmissionsContainer"/> so the code can ship before the
    /// <c>cosmosdb__NewsPodcastsContainer</c> app setting exists. In backups. Created by Bicep, never by the
    /// application.
    /// </summary>
    public string NewsPodcastsContainer { get; set; } = DefaultNewsPodcastsContainer;

    public const string DefaultNewsPodcastsContainer = "NewsPodcasts";

    public bool? UseGateway { get; set; }
}
