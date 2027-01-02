using Microsoft.Azure.Cosmos;

namespace RedditPodcastPoster.Persistence.Abstractions.Factories;

public interface ICosmosDbContainerFactory
{
    Container CreatePodcastsContainer();
    Container CreateEpisodesContainer();
    Container CreateTvShowsContainer();
    Container CreateTvShowEpisodesContainer();
    Container CreateFilmsContainer();
    Container CreateNewsOrganisationsContainer();
    Container CreateNewsShowsContainer();
    Container CreateNewsPodcastsContainer();
    Container CreateNewsReportsContainer();
    Container CreateSubjectsContainer();
    Container CreatePeopleContainer();
    Container CreateActivitiesContainer();
    Container CreateDiscoveryContainer();
    Container CreateDiscoverySubmissionsContainer();
    Container CreateLookUpsContainer();
    Container CreateFileKeyClaimsContainer();
    Container CreateTitleCasingRulesContainer();
    Container CreatePushSubscriptionsContainer();
    Container CreateEpisodeLookupMissesContainer();
    Container CreateParentKindTransferJobsContainer();
    Container CreateIndexPreviewHandoffsContainer();
    Container CreateStagedSubmissionsContainer();
    Container CreateStagedSubmissionClaimsContainer();
    Container CreateBacklogConfirmJobsContainer();
    Container CreateDiscoveryIdentityHoldsContainer();

    Container CreateLateUploadHoldsContainer();
    Container CreateParentMergeJobsContainer();
    Container CreateParentMergeBackupsContainer();
}
