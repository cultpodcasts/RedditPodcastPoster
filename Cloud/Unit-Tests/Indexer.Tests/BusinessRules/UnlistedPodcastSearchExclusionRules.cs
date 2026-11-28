using FluentAssertions;
using RedditPodcastPoster.EntitySearchIndexer;
using RedditPodcastPoster.EntitySearchIndexer.D1Search;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using Xunit;

namespace Indexer.Tests.BusinessRules;

/// <summary>
/// #1606: an unlisted podcast's episodes stay in Cosmos for curator/discovery but must never be search-pushed.
/// </summary>
public class UnlistedPodcastSearchExclusionRules
{
    private readonly DomainTestFixture _fixture = new();

    [Fact(DisplayName =
        "Plain English rule: when a podcast is unlisted, then its episodes are excluded from Azure search and D1, " +
        "because unlisted series are indexed for curators only and must never appear in public search (#1606).")]
    public void unlisted_podcast_episodes_excluded_from_search()
    {
        // Arrange
        var podcast = _fixture.CreatePodcast(p => p.Unlisted = true);
        var episode = _fixture.CreateStoredEpisodeWithSpotifyOnly(podcast);
        episode.Removed = false;
        episode.ParentRemoved = null;
        episode.ParentUnlisted = true;
        episode.ApprovalStatus = null;

        // Act
        var azure = EpisodeSearchIndexEligibility.ShouldExcludeFromSearch(podcast, episode);
        var d1 = D1SearchEligibility.ShouldExclude(podcast, episode);

        // Assert
        azure.Should().BeTrue();
        d1.Should().BeTrue();
    }

    [Fact(DisplayName =
        "Plain English rule: when a podcast is listed (unlisted null/false), then an ordinary episode is not excluded from search, " +
        "because the unlisted gate only applies when the parent flag is set (#1606).")]
    public void listed_podcast_episodes_remain_searchable()
    {
        // Arrange
        var podcast = _fixture.CreatePodcast(p => p.Unlisted = null);
        var episode = _fixture.CreateStoredEpisodeWithSpotifyOnly(podcast);
        episode.Removed = false;
        episode.ParentRemoved = null;
        episode.ParentUnlisted = null;
        episode.ApprovalStatus = null;

        // Act
        var azure = EpisodeSearchIndexEligibility.ShouldExcludeFromSearch(podcast, episode);
        var d1 = D1SearchEligibility.ShouldExclude(podcast, episode);

        // Assert
        azure.Should().BeFalse();
        d1.Should().BeFalse();
    }

    [Fact(DisplayName =
        "Plain English rule: when SetPodcastProperties runs on an unlisted podcast, then ParentUnlisted is denormalised true on the episode, " +
        "because the Azure pull indexer filters on parentUnlisted the same way it filters parentRemoved (#1606).")]
    public void set_podcast_properties_denormalises_parent_unlisted()
    {
        // Arrange
        var podcast = _fixture.CreatePodcast(p => p.Unlisted = true);
        var episode = _fixture.CreateStoredEpisodeWithSpotifyOnly(podcast);
        episode.ParentUnlisted = null;

        // Act
        var (updated, _) = episode.SetPodcastProperties(podcast);

        // Assert
        updated.Should().BeTrue();
        episode.ParentUnlisted.Should().BeTrue();
    }
}
