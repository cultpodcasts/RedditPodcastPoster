using FluentAssertions;
using RedditPodcastPoster.Persistence.Configuration;
using RedditPodcastPoster.Persistence.Validators;

namespace RedditPodcastPoster.Persistence.Tests;

public class CosmosDbSettingsValidatorTests
{
    private readonly CosmosDbSettingsValidator _validator = new();

    [Fact(DisplayName = "Succeeds when all required Cosmos DB settings are set")]
    public void Succeeds_when_all_required_values_are_set()
    {
        // Arrange
        var options = ValidOptions();

        // Act
        var result = _validator.Validate(null, options);

        // Assert
        result.Succeeded.Should().BeTrue();
    }

    [Fact(DisplayName = "Fails when Endpoint is blank")]
    public void Fails_when_Endpoint_is_blank()
    {
        // Arrange
        var options = ValidOptions();
        options.Endpoint = " ";

        // Act
        var result = _validator.Validate(null, options);

        // Assert
        result.Failed.Should().BeTrue();
        result.FailureMessage.Should().Contain("Endpoint");
    }

    [Fact(DisplayName = "Fails when AuthKeyOrResourceToken is blank")]
    public void Fails_when_AuthKeyOrResourceToken_is_blank()
    {
        // Arrange
        var options = ValidOptions();
        options.AuthKeyOrResourceToken = "";

        // Act
        var result = _validator.Validate(null, options);

        // Assert
        result.Failed.Should().BeTrue();
        result.FailureMessage.Should().Contain("AuthKeyOrResourceToken");
    }

    [Fact(DisplayName = "Fails when DatabaseId is blank")]
    public void Fails_when_DatabaseId_is_blank()
    {
        // Arrange
        var options = ValidOptions();
        options.DatabaseId = "   ";

        // Act
        var result = _validator.Validate(null, options);

        // Assert
        result.Failed.Should().BeTrue();
        result.FailureMessage.Should().Contain("DatabaseId");
    }

    [Fact(DisplayName = "Fails when PodcastsContainer is blank")]
    public void Fails_when_PodcastsContainer_is_blank()
    {
        // Arrange
        var options = ValidOptions();
        options.PodcastsContainer = " ";

        // Act
        var result = _validator.Validate(null, options);

        // Assert
        result.Failed.Should().BeTrue();
        result.FailureMessage.Should().Contain("PodcastsContainer");
    }

    [Fact(DisplayName = "Fails when EpisodesContainer is blank")]
    public void Fails_when_EpisodesContainer_is_blank()
    {
        // Arrange
        var options = ValidOptions();
        options.EpisodesContainer = " ";

        // Act
        var result = _validator.Validate(null, options);

        // Assert
        result.Failed.Should().BeTrue();
        result.FailureMessage.Should().Contain("EpisodesContainer");
    }

    [Fact(DisplayName = "Fails when TvShowsContainer is blank")]
    public void Fails_when_TvShowsContainer_is_blank()
    {
        // Arrange
        var options = ValidOptions();
        options.TvShowsContainer = " ";

        // Act
        var result = _validator.Validate(null, options);

        // Assert
        result.Failed.Should().BeTrue();
        result.FailureMessage.Should().Contain("TvShowsContainer");
    }

    [Fact(DisplayName = "Fails when TvShowEpisodesContainer is blank")]
    public void Fails_when_TvShowEpisodesContainer_is_blank()
    {
        // Arrange
        var options = ValidOptions();
        options.TvShowEpisodesContainer = " ";

        // Act
        var result = _validator.Validate(null, options);

        // Assert
        result.Failed.Should().BeTrue();
        result.FailureMessage.Should().Contain("TvShowEpisodesContainer");
    }

    [Fact(DisplayName = "Fails when FilmsContainer is blank")]
    public void Fails_when_FilmsContainer_is_blank()
    {
        // Arrange
        var options = ValidOptions();
        options.FilmsContainer = " ";

        // Act
        var result = _validator.Validate(null, options);

        // Assert
        result.Failed.Should().BeTrue();
        result.FailureMessage.Should().Contain("FilmsContainer");
    }

    [Fact(DisplayName = "Fails when NewsOrganisationsContainer is blank")]
    public void Fails_when_NewsOrganisationsContainer_is_blank()
    {
        // Arrange
        var options = ValidOptions();
        options.NewsOrganisationsContainer = " ";

        // Act
        var result = _validator.Validate(null, options);

        // Assert
        result.Failed.Should().BeTrue();
        result.FailureMessage.Should().Contain("NewsOrganisationsContainer");
    }

    [Fact(DisplayName = "Fails when NewsShowsContainer is blank")]
    public void Fails_when_NewsShowsContainer_is_blank()
    {
        // Arrange
        var options = ValidOptions();
        options.NewsShowsContainer = " ";

        // Act
        var result = _validator.Validate(null, options);

        // Assert
        result.Failed.Should().BeTrue();
        result.FailureMessage.Should().Contain("NewsShowsContainer");
    }

    [Fact(DisplayName = "Fails when NewsPodcastsContainer is blank")]
    public void Fails_when_NewsPodcastsContainer_is_blank()
    {
        // Arrange
        var options = ValidOptions();
        options.NewsPodcastsContainer = " ";

        // Act
        var result = _validator.Validate(null, options);

        // Assert
        result.Failed.Should().BeTrue();
        result.FailureMessage.Should().Contain("NewsPodcastsContainer");
    }

    [Fact(DisplayName =
        "An unset NewsPodcastsContainer is NewsPodcasts, so a host without the app setting still starts.")]
    public void Unset_NewsPodcastsContainer_defaults_to_NewsPodcasts()
    {
        // Arrange
        var options = ValidOptions();

        // Act
        var result = _validator.Validate(null, options);

        // Assert
        result.Succeeded.Should().BeTrue();
        options.NewsPodcastsContainer.Should().Be("NewsPodcasts");
    }

    [Fact(DisplayName = "Fails when NewsReportsContainer is blank")]
    public void Fails_when_NewsReportsContainer_is_blank()
    {
        // Arrange
        var options = ValidOptions();
        options.NewsReportsContainer = " ";

        // Act
        var result = _validator.Validate(null, options);

        // Assert
        result.Failed.Should().BeTrue();
        result.FailureMessage.Should().Contain("NewsReportsContainer");
    }

    [Fact(DisplayName = "Fails when SubjectsContainer is blank")]
    public void Fails_when_SubjectsContainer_is_blank()
    {
        // Arrange
        var options = ValidOptions();
        options.SubjectsContainer = " ";

        // Act
        var result = _validator.Validate(null, options);

        // Assert
        result.Failed.Should().BeTrue();
        result.FailureMessage.Should().Contain("SubjectsContainer");
    }

    [Fact(DisplayName = "Fails when PeopleContainer is blank")]
    public void Fails_when_PeopleContainer_is_blank()
    {
        // Arrange
        var options = ValidOptions();
        options.PeopleContainer = " ";

        // Act
        var result = _validator.Validate(null, options);

        // Assert
        result.Failed.Should().BeTrue();
        result.FailureMessage.Should().Contain("PeopleContainer");
    }

    [Fact(DisplayName = "Fails when ActivitiesContainer is blank")]
    public void Fails_when_ActivitiesContainer_is_blank()
    {
        // Arrange
        var options = ValidOptions();
        options.ActivitiesContainer = " ";

        // Act
        var result = _validator.Validate(null, options);

        // Assert
        result.Failed.Should().BeTrue();
        result.FailureMessage.Should().Contain("ActivitiesContainer");
    }

    [Fact(DisplayName = "Fails when DiscoveryContainer is blank")]
    public void Fails_when_DiscoveryContainer_is_blank()
    {
        // Arrange
        var options = ValidOptions();
        options.DiscoveryContainer = " ";

        // Act
        var result = _validator.Validate(null, options);

        // Assert
        result.Failed.Should().BeTrue();
        result.FailureMessage.Should().Contain("DiscoveryContainer");
    }

    [Fact(DisplayName = "Fails when DiscoverySubmissionsContainer is blank, because held supervised discovery submits need their own container")]
    public void Fails_when_DiscoverySubmissionsContainer_is_blank()
    {
        // Arrange
        var options = ValidOptions();
        options.DiscoverySubmissionsContainer = " ";

        // Act
        var result = _validator.Validate(null, options);

        // Assert
        result.Failed.Should().BeTrue();
        result.FailureMessage.Should().Contain("DiscoverySubmissionsContainer");
    }

    [Fact(DisplayName = "Fails when LookUpsContainer is blank")]
    public void Fails_when_LookUpsContainer_is_blank()
    {
        // Arrange
        var options = ValidOptions();
        options.LookUpsContainer = " ";

        // Act
        var result = _validator.Validate(null, options);

        // Assert
        result.Failed.Should().BeTrue();
        result.FailureMessage.Should().Contain("LookUpsContainer");
        result.FailureMessage.Should().Contain("dotnet user-secrets");
        result.FailureMessage.Should().Contain("secrets.json");
    }

    [Fact(DisplayName = "Fails when FileKeyClaimsContainer is blank")]
    public void Fails_when_FileKeyClaimsContainer_is_blank()
    {
        // Arrange
        var options = ValidOptions();
        options.FileKeyClaimsContainer = " ";

        // Act
        var result = _validator.Validate(null, options);

        // Assert
        result.Failed.Should().BeTrue();
        result.FailureMessage.Should().Contain("FileKeyClaimsContainer");
    }

    [Fact(DisplayName = "Fails when TitleCasingRulesContainer is blank")]
    public void Fails_when_TitleCasingRulesContainer_is_blank()
    {
        // Arrange
        var options = ValidOptions();
        options.TitleCasingRulesContainer = " ";

        // Act
        var result = _validator.Validate(null, options);

        // Assert
        result.Failed.Should().BeTrue();
        result.FailureMessage.Should().Contain("TitleCasingRulesContainer");
    }

    [Fact(DisplayName = "Fails when PushSubscriptionsContainer is blank")]
    public void Fails_when_PushSubscriptionsContainer_is_blank()
    {
        // Arrange
        var options = ValidOptions();
        options.PushSubscriptionsContainer = " ";

        // Act
        var result = _validator.Validate(null, options);

        // Assert
        result.Failed.Should().BeTrue();
        result.FailureMessage.Should().Contain("PushSubscriptionsContainer");
    }

    [Fact(DisplayName = "Fails when EpisodeLookupMissesContainer is blank")]
    public void Fails_when_EpisodeLookupMissesContainer_is_blank()
    {
        // Arrange
        var options = ValidOptions();
        options.EpisodeLookupMissesContainer = " ";

        // Act
        var result = _validator.Validate(null, options);

        // Assert
        result.Failed.Should().BeTrue();
        result.FailureMessage.Should().Contain("EpisodeLookupMissesContainer");
    }

    [Fact(DisplayName = "Fails when ParentKindTransferJobsContainer is blank")]
    public void Fails_when_ParentKindTransferJobsContainer_is_blank()
    {
        // Arrange
        var options = ValidOptions();
        options.ParentKindTransferJobsContainer = " ";

        // Act
        var result = _validator.Validate(null, options);

        // Assert
        result.Failed.Should().BeTrue();
        result.FailureMessage.Should().Contain("ParentKindTransferJobsContainer");
        result.FailureMessage.Should().Contain("cosmosdb__ParentKindTransferJobsContainer");
    }

    [Fact(DisplayName =
        "Succeeds when StagedSubmissionsContainer is not configured and defaults to StagedSubmissions, because the " +
        "staged-submission code ships before the app setting exists (#1678).")]
    public void Succeeds_when_StagedSubmissionsContainer_is_not_configured()
    {
        // Arrange
        var options = ValidOptions();

        // Act
        var result = _validator.Validate(null, options);

        // Assert
        result.Succeeded.Should().BeTrue();
        options.StagedSubmissionsContainer.Should().Be("StagedSubmissions");
    }

    [Fact(DisplayName = "Fails when StagedSubmissionsContainer is set to blank")]
    public void Fails_when_StagedSubmissionsContainer_is_blank()
    {
        // Arrange
        var options = ValidOptions();
        options.StagedSubmissionsContainer = " ";

        // Act
        var result = _validator.Validate(null, options);

        // Assert
        result.Failed.Should().BeTrue();
        result.FailureMessage.Should().Contain("StagedSubmissionsContainer");
        result.FailureMessage.Should().Contain("cosmosdb__StagedSubmissionsContainer");
    }

    [Fact(DisplayName =
        "Succeeds when StagedSubmissionClaimsContainer is not configured and defaults to StagedSubmissionClaims, " +
        "because the claim code ships before the app setting exists (#1698).")]
    public void Succeeds_when_StagedSubmissionClaimsContainer_is_not_configured()
    {
        // Arrange
        var options = ValidOptions();

        // Act
        var result = _validator.Validate(null, options);

        // Assert
        result.Succeeded.Should().BeTrue();
        options.StagedSubmissionClaimsContainer.Should().Be("StagedSubmissionClaims");
    }

    [Fact(DisplayName = "Fails when StagedSubmissionClaimsContainer is set to blank")]
    public void Fails_when_StagedSubmissionClaimsContainer_is_blank()
    {
        // Arrange
        var options = ValidOptions();
        options.StagedSubmissionClaimsContainer = " ";

        // Act
        var result = _validator.Validate(null, options);

        // Assert
        result.Failed.Should().BeTrue();
        result.FailureMessage.Should().Contain("cosmosdb__StagedSubmissionClaimsContainer");
    }

    [Fact(DisplayName =
        "Succeeds when BacklogConfirmJobsContainer is not configured and defaults to BacklogConfirmJobs, because the " +
        "backlog-confirm job code ships before the app setting exists (#1668).")]
    public void Succeeds_when_BacklogConfirmJobsContainer_is_not_configured()
    {
        // Arrange
        var options = ValidOptions();

        // Act
        var result = _validator.Validate(null, options);

        // Assert
        result.Succeeded.Should().BeTrue();
        options.BacklogConfirmJobsContainer.Should().Be("BacklogConfirmJobs");
    }

    [Fact(DisplayName = "Fails when BacklogConfirmJobsContainer is set to blank")]
    public void Fails_when_BacklogConfirmJobsContainer_is_blank()
    {
        // Arrange
        var options = ValidOptions();
        options.BacklogConfirmJobsContainer = " ";

        // Act
        var result = _validator.Validate(null, options);

        // Assert
        result.Failed.Should().BeTrue();
        result.FailureMessage.Should().Contain("cosmosdb__BacklogConfirmJobsContainer");
    }

    [Fact(DisplayName =
        "Succeeds when DiscoveryIdentityHoldsContainer is not configured and defaults to DiscoveryIdentityHolds, because the " +
        "discovery identity hold code ships before the app setting exists (#1703).")]
    public void Succeeds_when_DiscoveryIdentityHoldsContainer_is_not_configured()
    {
        // Arrange
        var options = ValidOptions();

        // Act
        var result = _validator.Validate(null, options);

        // Assert
        result.Succeeded.Should().BeTrue();
        options.DiscoveryIdentityHoldsContainer.Should().Be("DiscoveryIdentityHolds");
    }

    [Fact(DisplayName = "Fails when DiscoveryIdentityHoldsContainer is set to blank")]
    public void Fails_when_DiscoveryIdentityHoldsContainer_is_blank()
    {
        // Arrange
        var options = ValidOptions();
        options.DiscoveryIdentityHoldsContainer = " ";

        // Act
        var result = _validator.Validate(null, options);

        // Assert
        result.Failed.Should().BeTrue();
        result.FailureMessage.Should().Contain("cosmosdb__DiscoveryIdentityHoldsContainer");
    }

    [Fact(DisplayName = "Fails when IndexPreviewHandoffsContainer is blank")]
    public void Fails_when_IndexPreviewHandoffsContainer_is_blank()
    {
        // Arrange
        var options = ValidOptions();
        options.IndexPreviewHandoffsContainer = " ";

        // Act
        var result = _validator.Validate(null, options);

        // Assert
        result.Failed.Should().BeTrue();
        result.FailureMessage.Should().Contain("IndexPreviewHandoffsContainer");
    }

    private static CosmosDbSettings ValidOptions() => new()
    {
        Endpoint = "https://example.documents.azure.com:443/",
        AuthKeyOrResourceToken = "key",
        DatabaseId = "db",
        PodcastsContainer = "podcasts",
        EpisodesContainer = "episodes",
        TvShowsContainer = "tvshows",
        TvShowEpisodesContainer = "tvshowepisodes",
        FilmsContainer = "films",
        NewsOrganisationsContainer = "newsorganisations",
        NewsShowsContainer = "newsshows",
        NewsReportsContainer = "newsreports",
        SubjectsContainer = "subjects",
        PeopleContainer = "people",
        ActivitiesContainer = "activities",
        DiscoveryContainer = "discovery",
        DiscoverySubmissionsContainer = "discovery-submissions",
        LookUpsContainer = "lookups",
        FileKeyClaimsContainer = "filekeyclaims",
        TitleCasingRulesContainer = "titlecasingrules",
        PushSubscriptionsContainer = "push",
        EpisodeLookupMissesContainer = "episodelookupmisses",
        ParentKindTransferJobsContainer = "parentkindtransferjobs",
        IndexPreviewHandoffsContainer = "indexpreviewhandoffs"
    };
}
