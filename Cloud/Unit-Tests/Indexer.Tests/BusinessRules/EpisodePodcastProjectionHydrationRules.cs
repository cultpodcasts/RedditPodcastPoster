using FluentAssertions;
using RedditPodcastPoster.EntitySearchIndexer.D1Search;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.Models.Episodes;
using Xunit;

namespace Indexer.Tests.BusinessRules;

public class EpisodePodcastProjectionHydrationRules
{
    private readonly DomainTestFixture _fixture = new();

    [Fact(DisplayName =
        "An episode whose podcastName, publisherSearchTerms and parentRemoved match the live podcast does not need " +
        "hydration, because SetPodcastProperties would not change those fields (#1477).")]
    public void matching_projection_does_not_need_hydration()
    {
        // Arrange
        var podcast = _fixture.CreatePodcast();
        podcast.SearchTerms = _fixture.CreateTitle();
        podcast.Removed = null;
        var episode = _fixture.CreateStoredEpisode(podcast);
        episode.SetPodcastProperties(podcast);

        // Act
        var needs = EpisodePodcastProjectionHydration.NeedsHydration(podcast, episode);
        var mismatch = EpisodePodcastProjectionHydration.Describe(podcast, episode);

        // Assert
        needs.Should().BeFalse();
        mismatch.Any.Should().BeFalse();
        D1SearchEpisodeParentProjection.IsBehind(podcast, episode).Should().BeFalse();
    }

    [Fact(DisplayName =
        "An episode whose podcastName lags a rename needs hydration, and IsBehind stays true for the D1 re-send " +
        "path, because seriesName comes from the live podcast name (#1477).")]
    public void rename_lag_needs_hydration()
    {
        // Arrange
        var podcast = _fixture.CreatePodcast();
        var episode = _fixture.CreateStoredEpisode(podcast);
        episode.SetPodcastProperties(podcast);
        podcast.Name = _fixture.CreateTitle();

        // Act
        var mismatch = EpisodePodcastProjectionHydration.Describe(podcast, episode);

        // Assert
        mismatch.PodcastName.Should().BeTrue();
        mismatch.Any.Should().BeTrue();
        EpisodePodcastProjectionHydration.NeedsHydration(podcast, episode).Should().BeTrue();
        D1SearchEpisodeParentProjection.IsBehind(podcast, episode).Should().BeTrue();
    }

    [Fact(DisplayName =
        "An episode whose publisherSearchTerms lag the live podcast needs hydration, because D1 indexes those " +
        "terms from the live podcast and a lagging projection is re-sent on every podcast _ts bump (#1477).")]
    public void search_terms_lag_needs_hydration()
    {
        // Arrange
        var podcast = _fixture.CreatePodcast();
        podcast.SearchTerms = _fixture.CreateTitle();
        var episode = _fixture.CreateStoredEpisode(podcast);
        episode.SetPodcastProperties(podcast);
        podcast.SearchTerms = _fixture.CreateTitle();

        // Act
        var mismatch = EpisodePodcastProjectionHydration.Describe(podcast, episode);

        // Assert
        mismatch.PublisherSearchTerms.Should().BeTrue();
        mismatch.PodcastName.Should().BeFalse();
        EpisodePodcastProjectionHydration.NeedsHydration(podcast, episode).Should().BeTrue();
        D1SearchEpisodeParentProjection.IsBehind(podcast, episode).Should().BeTrue();
    }

    [Fact(DisplayName =
        "An episode whose parentRemoved lags the live podcast needs hydration even when name and search terms " +
        "match, because D1 eligibility reads the denormalised parentRemoved and a clear of podcast.removed does " +
        "not always hydrate children (#1477).")]
    public void parent_removed_lag_needs_hydration_without_d1_is_behind()
    {
        // Arrange
        var podcast = _fixture.CreatePodcast();
        podcast.Removed = null;
        var episode = _fixture.CreateStoredEpisode(podcast);
        episode.SetPodcastProperties(podcast);
        episode.ParentRemoved = true;

        // Act
        var mismatch = EpisodePodcastProjectionHydration.Describe(podcast, episode);

        // Assert
        mismatch.ParentRemoved.Should().BeTrue();
        mismatch.PodcastName.Should().BeFalse();
        mismatch.PublisherSearchTerms.Should().BeFalse();
        EpisodePodcastProjectionHydration.NeedsHydration(podcast, episode).Should().BeTrue();
        D1SearchEpisodeParentProjection.IsBehind(podcast, episode).Should().BeFalse();
    }

    [Fact(DisplayName =
        "SetPodcastProperties clears every mismatch NeedsHydration reports, because the hydrate tool applies that " +
        "method before saving (#1477).")]
    public void set_podcast_properties_clears_hydration_need()
    {
        // Arrange
        var podcast = _fixture.CreatePodcast();
        podcast.SearchTerms = _fixture.CreateTitle();
        podcast.Removed = null;
        var episode = _fixture.CreateStoredEpisode(podcast);
        episode.SetPodcastProperties(podcast);
        podcast.Name = _fixture.CreateTitle();
        podcast.SearchTerms = _fixture.CreateTitle();
        podcast.Removed = true;
        EpisodePodcastProjectionHydration.NeedsHydration(podcast, episode).Should().BeTrue();

        // Act
        var (updated, _) = episode.SetPodcastProperties(podcast);

        // Assert
        updated.Should().BeTrue();
        EpisodePodcastProjectionHydration.NeedsHydration(podcast, episode).Should().BeFalse();
        D1SearchEpisodeParentProjection.IsBehind(podcast, episode).Should().BeFalse();
    }
}
