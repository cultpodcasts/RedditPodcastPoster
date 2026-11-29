using D1SearchReconcile;
using FluentAssertions;
using RedditPodcastPoster.EntitySearchIndexer.D1Search;
using Xunit;

namespace ConsoleApps.Composition.Tests;

/// <summary>#1478: Upsert Spectre elapsed must not include the full-scan Cosmos re-read.</summary>
public class D1SearchReconcileProgressBarRules
{
    [Fact(DisplayName =
        "Plain English rule: when an Upsert progress report still has Completed 0, then elapsed must not start yet, " +
        "because a full-scan re-reads Cosmos before any document is written and that wait must not inflate Upsert ETA (#1478).")]
    public void upsert_elapsed_does_not_start_while_completed_is_zero()
    {
        // Arrange
        // Upsert reports Completed 0 with a known total while catalogue.Read walks for pending ids.

        // Act
        var start = D1SearchReconcileProgressBar.ShouldStartElapsed(D1SearchReconcilePhase.Upsert, completed: 0);

        // Assert
        start.Should().BeFalse();
    }

    [Fact(DisplayName =
        "Plain English rule: when Upsert Completed advances past zero, then elapsed starts, because that is the first " +
        "written document and Elapsed/ETA should measure write work (#1478).")]
    public void upsert_elapsed_starts_once_a_document_is_written()
    {
        // Arrange
        // Flush reports Completed after D1 accepts an upsert batch.

        // Act
        var start = D1SearchReconcileProgressBar.ShouldStartElapsed(D1SearchReconcilePhase.Upsert, completed: 1);

        // Assert
        start.Should().BeTrue();
    }

    [Theory(DisplayName =
        "Plain English rule: when a non-Upsert phase reports any Completed count, then elapsed starts immediately, " +
        "because Catalogue/Inventory/Delete timers should include their whole phase (#1478).")]
    [InlineData(D1SearchReconcilePhase.Starting, 0)]
    [InlineData(D1SearchReconcilePhase.Catalogue, 0)]
    [InlineData(D1SearchReconcilePhase.Inventory, 0)]
    [InlineData(D1SearchReconcilePhase.Delete, 0)]
    public void other_phases_start_elapsed_even_at_completed_zero(D1SearchReconcilePhase phase, int completed)
    {
        // Arrange
        // First report for Catalogue often has Completed 0 while waiting for the first page.

        // Act
        var start = D1SearchReconcileProgressBar.ShouldStartElapsed(phase, completed);

        // Assert
        start.Should().BeTrue();
    }
}
