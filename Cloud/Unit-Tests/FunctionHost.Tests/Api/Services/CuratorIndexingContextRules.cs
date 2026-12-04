using Api.Services;
using FluentAssertions;
using RedditPodcastPoster.Configuration.Options;
using Xunit;

namespace FunctionHost.Tests.Api.Services;

public class CuratorIndexingContextRules
{
    [Fact(DisplayName =
        "Default curator index keeps ReleasedSince from indexer ReleasedDaysAgo so hub Index stays a short lookback.")]
    public void default_curator_index_keeps_released_since_lookback()
    {
        // Arrange
        var options = new IndexerOptions { ReleasedDaysAgo = 2 };

        // Act
        var context = CuratorIndexingContext.Create(options);

        // Assert
        context.ReleasedSince.Should().NotBeNull();
        context.IndexSpotify.Should().BeTrue();
        context.SkipPodcastDiscovery.Should().BeTrue();
        context.UseYouTubeIndexingHints.Should().BeFalse();
    }

    [Fact(DisplayName =
        "CreateBacklog sets ReleasedSince to UnixEpoch so PodcastUpdater accepts the context while the walk is still past the two-day hub Index floor.")]
    public void backlog_curator_index_uses_unix_epoch_released_since()
    {
        // Arrange
        // CreateBacklog needs no IndexerOptions; ReleasedSince is the far-past backlog floor.

        // Act
        var context = CuratorIndexingContext.CreateBacklog();

        // Assert
        context.ReleasedSince.Should().Be(CuratorIndexingContext.BacklogReleasedSince);
        context.ReleasedSince.Should().Be(DateTime.UnixEpoch);
        context.IndexSpotify.Should().BeTrue();
        context.SkipExpensiveYouTubeQueries.Should().BeFalse();
        context.SkipExpensiveSpotifyQueries.Should().BeFalse();
        context.SkipPodcastDiscovery.Should().BeTrue();
        context.UseYouTubeIndexingHints.Should().BeFalse();
    }

    [Fact(DisplayName =
        "Create still requires ReleasedDaysAgo; CreateBacklog does not, because it uses the fixed backlog ReleasedSince floor.")]
    public void default_requires_released_days_ago_but_backlog_does_not()
    {
        // Arrange
        var options = new IndexerOptions { ReleasedDaysAgo = null };

        // Act
        var actDefault = () => CuratorIndexingContext.Create(options);
        var actBacklog = () => CuratorIndexingContext.CreateBacklog();

        // Assert
        actDefault.Should().Throw<InvalidOperationException>();
        actBacklog().ReleasedSince.Should().Be(CuratorIndexingContext.BacklogReleasedSince);
    }

    [Fact(DisplayName =
        "CreateBacklog opts into the preview hand-off while the hub Index does not, because only the backlog preview and confirm share a catalogue walk (#1656).")]
    public void only_the_backlog_context_uses_the_preview_handoff()
    {
        // Arrange
        var options = new IndexerOptions { ReleasedDaysAgo = 2 };

        // Act
        var backlog = CuratorIndexingContext.CreateBacklog();
        var hub = CuratorIndexingContext.Create(options);

        // Assert
        backlog.UseBacklogPreviewHandoff.Should().BeTrue();
        backlog.RequireBacklogPreviewHandoff.Should().BeFalse();
        backlog.PreviewedEpisodes.Should().BeNull();
        hub.UseBacklogPreviewHandoff.Should().BeFalse();
        hub.RequireBacklogPreviewHandoff.Should().BeFalse();
        CuratorIndexingContext.CreateBacklog(requirePreview: true).RequireBacklogPreviewHandoff.Should().BeTrue();
    }

    [Fact(DisplayName =
        "Only the backlog index context scopes enrichment to added and merged episodes, because the hub Index keeps its two-day window and the whole stored back catalogue is in window only for the epoch-floored backlog confirm (#1661).")]
    public void only_the_backlog_context_scopes_enrichment_to_added_and_merged_episodes()
    {
        // Arrange
        var options = new IndexerOptions { ReleasedDaysAgo = 2 };

        // Act
        var backlog = CuratorIndexingContext.CreateBacklog();
        var backlogConfirm = CuratorIndexingContext.CreateBacklog(requirePreview: true);
        var hub = CuratorIndexingContext.Create(options);

        // Assert
        backlog.ScopesEnrichmentToAddedAndMerged.Should().BeTrue();
        backlogConfirm.ScopesEnrichmentToAddedAndMerged.Should().BeTrue();
        hub.ScopesEnrichmentToAddedAndMerged.Should().BeFalse();
    }
}