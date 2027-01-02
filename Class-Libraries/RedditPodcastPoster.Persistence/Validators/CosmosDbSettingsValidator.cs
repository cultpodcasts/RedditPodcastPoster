using Microsoft.Extensions.Options;
using RedditPodcastPoster.Persistence.Configuration;

namespace RedditPodcastPoster.Persistence.Validators;

public class CosmosDbSettingsValidator : IValidateOptions<CosmosDbSettings>
{
    public ValidateOptionsResult Validate(string? name, CosmosDbSettings options)
    {
        if (string.IsNullOrWhiteSpace(options.Endpoint))
        {
            return ValidateOptionsResult.Fail(
                $"{nameof(CosmosDbSettings)}.{nameof(CosmosDbSettings.Endpoint)} must not be null or empty (config key: cosmosdb__Endpoint).");
        }

        if (string.IsNullOrWhiteSpace(options.AuthKeyOrResourceToken))
        {
            return ValidateOptionsResult.Fail(
                $"{nameof(CosmosDbSettings)}.{nameof(CosmosDbSettings.AuthKeyOrResourceToken)} must not be null or empty (config key: cosmosdb__AuthKeyOrResourceToken).");
        }

        if (string.IsNullOrWhiteSpace(options.DatabaseId))
        {
            return ValidateOptionsResult.Fail(
                $"{nameof(CosmosDbSettings)}.{nameof(CosmosDbSettings.DatabaseId)} must not be null or empty (config key: cosmosdb__DatabaseId).");
        }

        if (string.IsNullOrWhiteSpace(options.PodcastsContainer))
        {
            return ValidateOptionsResult.Fail(
                $"{nameof(CosmosDbSettings)}.{nameof(CosmosDbSettings.PodcastsContainer)} must not be null or empty (config key: cosmosdb__PodcastsContainer).");
        }

        if (string.IsNullOrWhiteSpace(options.EpisodesContainer))
        {
            return ValidateOptionsResult.Fail(
                $"{nameof(CosmosDbSettings)}.{nameof(CosmosDbSettings.EpisodesContainer)} must not be null or empty (config key: cosmosdb__EpisodesContainer).");
        }

        if (string.IsNullOrWhiteSpace(options.TvShowsContainer))
        {
            return ValidateOptionsResult.Fail(
                $"{nameof(CosmosDbSettings)}.{nameof(CosmosDbSettings.TvShowsContainer)} must not be null or empty (config key: cosmosdb__TvShowsContainer).");
        }

        if (string.IsNullOrWhiteSpace(options.TvShowEpisodesContainer))
        {
            return ValidateOptionsResult.Fail(
                $"{nameof(CosmosDbSettings)}.{nameof(CosmosDbSettings.TvShowEpisodesContainer)} must not be null or empty (config key: cosmosdb__TvShowEpisodesContainer).");
        }

        if (string.IsNullOrWhiteSpace(options.FilmsContainer))
        {
            return ValidateOptionsResult.Fail(
                $"{nameof(CosmosDbSettings)}.{nameof(CosmosDbSettings.FilmsContainer)} must not be null or empty (config key: cosmosdb__FilmsContainer).");
        }

        if (string.IsNullOrWhiteSpace(options.NewsOrganisationsContainer))
        {
            return ValidateOptionsResult.Fail(
                $"{nameof(CosmosDbSettings)}.{nameof(CosmosDbSettings.NewsOrganisationsContainer)} must not be null or empty (config key: cosmosdb__NewsOrganisationsContainer).");
        }

        if (string.IsNullOrWhiteSpace(options.NewsShowsContainer))
        {
            return ValidateOptionsResult.Fail(
                $"{nameof(CosmosDbSettings)}.{nameof(CosmosDbSettings.NewsShowsContainer)} must not be null or empty (config key: cosmosdb__NewsShowsContainer).");
        }

        if (string.IsNullOrWhiteSpace(options.NewsReportsContainer))
        {
            return ValidateOptionsResult.Fail(
                $"{nameof(CosmosDbSettings)}.{nameof(CosmosDbSettings.NewsReportsContainer)} must not be null or empty (config key: cosmosdb__NewsReportsContainer).");
        }

        if (string.IsNullOrWhiteSpace(options.SubjectsContainer))
        {
            return ValidateOptionsResult.Fail(
                $"{nameof(CosmosDbSettings)}.{nameof(CosmosDbSettings.SubjectsContainer)} must not be null or empty (config key: cosmosdb__SubjectsContainer).");
        }

        if (string.IsNullOrWhiteSpace(options.PeopleContainer))
        {
            return ValidateOptionsResult.Fail(
                $"{nameof(CosmosDbSettings)}.{nameof(CosmosDbSettings.PeopleContainer)} must not be null or empty (config key: cosmosdb__PeopleContainer).");
        }

        if (string.IsNullOrWhiteSpace(options.ActivitiesContainer))
        {
            return ValidateOptionsResult.Fail(
                $"{nameof(CosmosDbSettings)}.{nameof(CosmosDbSettings.ActivitiesContainer)} must not be null or empty (config key: cosmosdb__ActivitiesContainer).");
        }

        if (string.IsNullOrWhiteSpace(options.DiscoveryContainer))
        {
            return ValidateOptionsResult.Fail(
                $"{nameof(CosmosDbSettings)}.{nameof(CosmosDbSettings.DiscoveryContainer)} must not be null or empty (config key: cosmosdb__DiscoveryContainer).");
        }

        if (string.IsNullOrWhiteSpace(options.DiscoverySubmissionsContainer))
        {
            return ValidateOptionsResult.Fail(
                $"{nameof(CosmosDbSettings)}.{nameof(CosmosDbSettings.DiscoverySubmissionsContainer)} must not be null or empty (config key: cosmosdb__DiscoverySubmissionsContainer).");
        }

        if (string.IsNullOrWhiteSpace(options.LookUpsContainer))
        {
            return ValidateOptionsResult.Fail(
                $"{nameof(CosmosDbSettings)}.{nameof(CosmosDbSettings.LookUpsContainer)} must not be null or empty (config key: cosmosdb__LookUpsContainer). " +
                "Locally, set cosmosdb:LookUpsContainer in dotnet user-secrets (secrets.json). The D1 push-retry queue (#1709) and the other LookUps singletons are stored in this container, and there is no default.");
        }

        if (string.IsNullOrWhiteSpace(options.FileKeyClaimsContainer))
        {
            return ValidateOptionsResult.Fail(
                $"{nameof(CosmosDbSettings)}.{nameof(CosmosDbSettings.FileKeyClaimsContainer)} must not be null or empty (config key: cosmosdb__FileKeyClaimsContainer).");
        }

        if (string.IsNullOrWhiteSpace(options.TitleCasingRulesContainer))
        {
            return ValidateOptionsResult.Fail(
                $"{nameof(CosmosDbSettings)}.{nameof(CosmosDbSettings.TitleCasingRulesContainer)} must not be null or empty (config key: cosmosdb__TitleCasingRulesContainer).");
        }

        if (string.IsNullOrWhiteSpace(options.PushSubscriptionsContainer))
        {
            return ValidateOptionsResult.Fail(
                $"{nameof(CosmosDbSettings)}.{nameof(CosmosDbSettings.PushSubscriptionsContainer)} must not be null or empty (config key: cosmosdb__PushSubscriptionsContainer).");
        }

        if (string.IsNullOrWhiteSpace(options.EpisodeLookupMissesContainer))
        {
            return ValidateOptionsResult.Fail(
                $"{nameof(CosmosDbSettings)}.{nameof(CosmosDbSettings.EpisodeLookupMissesContainer)} must not be null or empty (config key: cosmosdb__EpisodeLookupMissesContainer).");
        }

        if (string.IsNullOrWhiteSpace(options.ParentKindTransferJobsContainer))
        {
            return ValidateOptionsResult.Fail(
                $"{nameof(CosmosDbSettings)}.{nameof(CosmosDbSettings.ParentKindTransferJobsContainer)} must not be null or empty (config key: cosmosdb__ParentKindTransferJobsContainer).");
        }

        if (string.IsNullOrWhiteSpace(options.IndexPreviewHandoffsContainer))
        {
            return ValidateOptionsResult.Fail(
                $"{nameof(CosmosDbSettings)}.{nameof(CosmosDbSettings.IndexPreviewHandoffsContainer)} must not be null or empty (config key: cosmosdb__IndexPreviewHandoffsContainer).");
        }

        if (string.IsNullOrWhiteSpace(options.NewsPodcastsContainer))
        {
            return ValidateOptionsResult.Fail(
                $"{nameof(CosmosDbSettings)}.{nameof(CosmosDbSettings.NewsPodcastsContainer)} must not be blank when set (config key: cosmosdb__NewsPodcastsContainer; omit it to use '{CosmosDbSettings.DefaultNewsPodcastsContainer}').");
        }

        if (string.IsNullOrWhiteSpace(options.StagedSubmissionsContainer))
        {
            return ValidateOptionsResult.Fail(
                $"{nameof(CosmosDbSettings)}.{nameof(CosmosDbSettings.StagedSubmissionsContainer)} must not be blank when set (config key: cosmosdb__StagedSubmissionsContainer; omit it to use '{CosmosDbSettings.DefaultStagedSubmissionsContainer}').");
        }

        if (string.IsNullOrWhiteSpace(options.BacklogConfirmJobsContainer))
        {
            return ValidateOptionsResult.Fail(
                $"{nameof(CosmosDbSettings)}.{nameof(CosmosDbSettings.BacklogConfirmJobsContainer)} must not be blank when set (config key: cosmosdb__BacklogConfirmJobsContainer; omit it to use '{CosmosDbSettings.DefaultBacklogConfirmJobsContainer}').");
        }

        if (string.IsNullOrWhiteSpace(options.ParentMergeJobsContainer))
        {
            return ValidateOptionsResult.Fail(
                $"{nameof(CosmosDbSettings)}.{nameof(CosmosDbSettings.ParentMergeJobsContainer)} must not be blank when set (config key: cosmosdb__ParentMergeJobsContainer; omit it to use '{CosmosDbSettings.DefaultParentMergeJobsContainer}').");
        }

        if (string.IsNullOrWhiteSpace(options.ParentMergeBackupsContainer))
        {
            return ValidateOptionsResult.Fail(
                $"{nameof(CosmosDbSettings)}.{nameof(CosmosDbSettings.ParentMergeBackupsContainer)} must not be blank when set (config key: cosmosdb__ParentMergeBackupsContainer; omit it to use '{CosmosDbSettings.DefaultParentMergeBackupsContainer}').");
        }

        if (string.IsNullOrWhiteSpace(options.LateUploadHoldsContainer))
        {
            return ValidateOptionsResult.Fail(
                $"{nameof(CosmosDbSettings)}.{nameof(CosmosDbSettings.LateUploadHoldsContainer)} must not be blank when set (config key: cosmosdb__LateUploadHoldsContainer; omit it to use '{CosmosDbSettings.DefaultLateUploadHoldsContainer}').");
        }

        if (string.IsNullOrWhiteSpace(options.DiscoveryIdentityHoldsContainer))
        {
            return ValidateOptionsResult.Fail(
                $"{nameof(CosmosDbSettings)}.{nameof(CosmosDbSettings.DiscoveryIdentityHoldsContainer)} must not be blank when set (config key: cosmosdb__DiscoveryIdentityHoldsContainer; omit it to use '{CosmosDbSettings.DefaultDiscoveryIdentityHoldsContainer}').");
        }

        if (string.IsNullOrWhiteSpace(options.StagedSubmissionClaimsContainer))
        {
            return ValidateOptionsResult.Fail(
                $"{nameof(CosmosDbSettings)}.{nameof(CosmosDbSettings.StagedSubmissionClaimsContainer)} must not be blank when set (config key: cosmosdb__StagedSubmissionClaimsContainer; omit it to use '{CosmosDbSettings.DefaultStagedSubmissionClaimsContainer}').");
        }

        return ValidateOptionsResult.Success;
    }
}
