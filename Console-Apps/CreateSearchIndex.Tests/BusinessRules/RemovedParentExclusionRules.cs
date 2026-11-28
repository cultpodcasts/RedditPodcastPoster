using CreateSearchIndex;
using FluentAssertions;
using RedditPodcastPoster.Models.Catalogue;
using RedditPodcastPoster.Persistence.Configuration;

namespace CreateSearchIndex.Tests;

/// <summary>
/// Guardrail: the search pull SQL must never index a playable whose parent (podcast, TV show or news
/// organisation) is removed. Synthetic container names only.
/// </summary>
public class RemovedParentExclusionRules
{
    private static string WhereClause(string query)
    {
        var where = query.IndexOf(" WHERE ", StringComparison.Ordinal);
        where.Should().BePositive("the pull SQL needs a WHERE clause");
        return query[where..];
    }

    [Fact(DisplayName =
        "The episode data source SQL excludes episodes whose podcast is removed, using parentRemoved (absent, null or false = kept), " +
        "because episodes of removed podcasts must never be indexed in search.")]
    public void episode_datasource_sql_excludes_parentRemoved_episodes()
    {
        // Arrange
        var query = CreateSearchIndexProcessor.EpisodeDataSourceQuery();

        // Act
        var where = WhereClause(query);

        // Assert
        where.Should().Contain(Playable.CosmosParentNotRemovedSql);
        where.Should().Contain("(NOT IS_DEFINED(e.parentRemoved) OR IS_NULL(e.parentRemoved) OR e.parentRemoved=false)");
    }

    [Fact(DisplayName =
        "The episode data source SQL also excludes episodes carrying the retired podcastRemoved key, " +
        "because the retired GATE 1 wire-rewrite rollback wrote podcastRemoved: true back and a removed podcast's episodes must stay out of search in either wire state.")]
    public void episode_datasource_sql_keeps_legacy_podcastRemoved_guard()
    {
        // Arrange
        var query = CreateSearchIndexProcessor.EpisodeDataSourceQuery();

        // Act
        var where = WhereClause(query);

        // Assert
        where.Should().Contain("(NOT IS_DEFINED(e.podcastRemoved) OR IS_NULL(e.podcastRemoved) OR e.podcastRemoved=false)");
    }

    [Fact(DisplayName =
        "The episode data source SQL ANDs the removed-podcast exclusions with the removed-episode exclusion before the high-water mark, " +
        "so no OR branch can let a removed podcast's episode through.")]
    public void episode_datasource_where_clause_is_and_of_exclusions()
    {
        // Arrange
        var query = CreateSearchIndexProcessor.EpisodeDataSourceQuery();

        // Act
        var where = WhereClause(query);

        // Assert
        where.Should().Be(
            " WHERE ((NOT IS_DEFINED(e.parentRemoved) OR IS_NULL(e.parentRemoved) OR e.parentRemoved=false)" +
            " AND (NOT IS_DEFINED(e.podcastRemoved) OR IS_NULL(e.podcastRemoved) OR e.podcastRemoved=false)" +
            $" AND {Playable.CosmosParentNotUnlistedSql})" +
            $" and {Playable.CosmosNotRemovedSql} and e._ts >= @HighWaterMark ORDER BY e._ts");
    }

    [Fact(DisplayName =
        "The episode data source SQL excludes episodes whose podcast is unlisted (parentUnlisted absent, null or false = kept), " +
        "because unlisted series must never appear in public search (#1606).")]
    public void episode_datasource_sql_excludes_parentUnlisted_episodes()
    {
        // Arrange
        var query = CreateSearchIndexProcessor.EpisodeDataSourceQuery();

        // Act
        var where = WhereClause(query);

        // Assert
        where.Should().Contain(Playable.CosmosParentNotUnlistedSql);
        where.Should().Contain("(NOT IS_DEFINED(e.parentUnlisted) OR IS_NULL(e.parentUnlisted) OR e.parentUnlisted=false)");
    }

    [Fact(DisplayName =
        "The episode data source SQL keeps an episode whose removed is absent, null or false, " +
        "because explicit null means the episode is not removed (same rule as Playable.IsRemoved / #1153) " +
        "and Cosmos null = false alone would drop those rows from search.")]
    public void episode_datasource_sql_treats_null_removed_as_not_removed()
    {
        // Arrange
        var query = CreateSearchIndexProcessor.EpisodeDataSourceQuery();

        // Act
        var where = WhereClause(query);

        // Assert
        where.Should().Contain(Playable.CosmosNotRemovedSql);
        where.Should().Contain("IS_NULL(e.removed)");
    }

    [Fact(DisplayName =
        "The TV show episode and news report data source SQL excludes items whose parent is removed (parentRemoved) and removed items, " +
        "because a removed TV show's or news organisation's playables must never be indexed in search.")]
    public void sibling_datasource_sql_excludes_removed_parents()
    {
        // Arrange
        var settings = new CosmosDbSettings
        {
            Endpoint = "https://synthetic.documents.example/", AuthKeyOrResourceToken = "synthetic",
            DatabaseId = "db", PodcastsContainer = "podcasts", EpisodesContainer = "episodes",
            TvShowsContainer = "tvshows", TvShowEpisodesContainer = "tvshowepisodes", FilmsContainer = "films",
            NewsOrganisationsContainer = "newsorganisations", NewsReportsContainer = "newsreports",
            SubjectsContainer = "subjects", PeopleContainer = "people", ActivitiesContainer = "activities",
            DiscoveryContainer = "discovery", DiscoverySubmissionsContainer = "submissions",
            LookUpsContainer = "lookups", FileKeyClaimsContainer = "filekeyclaims",
            TitleCasingRulesContainer = "titlecasing",
            PushSubscriptionsContainer = "push",
            EpisodeLookupMissesContainer = "episodelookupmisses"
        };

        // Act
        var siblings = PlayableSearchSources.Siblings(settings, "synthetic-index");

        // Assert
        siblings.Should().HaveCount(2);
        foreach (var sibling in siblings)
        {
            var where = WhereClause(sibling.Query);
            where.Should().StartWith(
                " WHERE ((NOT IS_DEFINED(c.parentRemoved) OR IS_NULL(c.parentRemoved) OR c.parentRemoved = false)" +
                $" AND {Playable.CosmosNotRemovedSqlFor("c")})",
                $"{sibling.ContentKind} must exclude removed parents and removed items");
        }
    }

    [Fact(DisplayName =
        "The TV show episode and news report data source SQL keeps a playable whose removed is absent, null or false, " +
        "because explicit null means the item is not removed (same rule as Playable.IsRemoved / #1153).")]
    public void sibling_datasource_sql_treats_null_removed_as_not_removed()
    {
        // Arrange
        var settings = new CosmosDbSettings
        {
            Endpoint = "https://synthetic.documents.example/", AuthKeyOrResourceToken = "synthetic",
            DatabaseId = "db", PodcastsContainer = "podcasts", EpisodesContainer = "episodes",
            TvShowsContainer = "tvshows", TvShowEpisodesContainer = "tvshowepisodes", FilmsContainer = "films",
            NewsOrganisationsContainer = "newsorganisations", NewsReportsContainer = "newsreports",
            SubjectsContainer = "subjects", PeopleContainer = "people", ActivitiesContainer = "activities",
            DiscoveryContainer = "discovery", DiscoverySubmissionsContainer = "submissions",
            LookUpsContainer = "lookups", FileKeyClaimsContainer = "filekeyclaims",
            TitleCasingRulesContainer = "titlecasing",
            PushSubscriptionsContainer = "push",
            EpisodeLookupMissesContainer = "episodelookupmisses"
        };

        // Act
        var siblings = PlayableSearchSources.Siblings(settings, "synthetic-index");

        // Assert
        foreach (var sibling in siblings)
        {
            var where = WhereClause(sibling.Query);
            where.Should().Contain(Playable.CosmosNotRemovedSqlFor("c"));
            where.Should().Contain("IS_NULL(c.removed)");
        }
    }
}
