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
    public bool? UseGateway { get; set; }
}
