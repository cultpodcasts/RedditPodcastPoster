using FluentAssertions;
using RedditPodcastPoster.Persistence.Configuration;
using RedditPodcastPoster.Search.Models;
using Xunit;

namespace CreateSearchIndex.Tests.BusinessRules;

public class YearOnlyReleaseCosmosSqlRules
{
    [Fact(DisplayName =
        "The news report pull query always says whether the release is only a year, true or false, so a report " +
        "given a full date loses the mark; no other pull query does (#2024).")]
    public void only_the_news_query_projects_the_year_only_mark()
    {
        // Arrange
        var settings = new CosmosDbSettings
        {
            Endpoint = "https://synthetic.documents.example/", AuthKeyOrResourceToken = "synthetic",
            DatabaseId = "db", PodcastsContainer = "podcasts", EpisodesContainer = "episodes",
            TvShowsContainer = "tvshows", TvShowEpisodesContainer = "tvshowepisodes", FilmsContainer = "films",
            NewsOrganisationsContainer = "newsorganisations", NewsShowsContainer = "newsshows", NewsReportsContainer = "newsreports",
            SubjectsContainer = "subjects", PeopleContainer = "people", ActivitiesContainer = "activities",
            DiscoveryContainer = "discovery", DiscoverySubmissionsContainer = "submissions",
            LookUpsContainer = "lookups", FileKeyClaimsContainer = "filekeyclaims",
            TitleCasingRulesContainer = "titlecasing",
            PushSubscriptionsContainer = "push",
            EpisodeLookupMissesContainer = "episodelookupmisses",
            ParentKindTransferJobsContainer = "parentkindtransferjobs",
            IndexPreviewHandoffsContainer = "indexpreviewhandoffs"
        };

        // Act
        var sources = PlayableSearchSources.Siblings(settings, "index");

        // Assert
        sources.Single(x => x.ContentKind == SearchContentKind.NewsReport).Query.Should()
            .Contain("IIF(IS_DEFINED(c.release) AND IS_NUMBER(c.release), true, false) as releaseYearOnly");
        sources.Single(x => x.ContentKind == SearchContentKind.TvShowEpisode).Query.Should()
            .NotContain("releaseYearOnly");
    }
}
