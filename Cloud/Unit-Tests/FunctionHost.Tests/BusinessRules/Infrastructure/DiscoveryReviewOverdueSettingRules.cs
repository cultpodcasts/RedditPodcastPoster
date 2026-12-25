using FluentAssertions;
using Xunit;

namespace FunctionHost.Tests.BusinessRules.Infrastructure;

public class DiscoveryReviewOverdueSettingRules
{
    [Fact(DisplayName =
        "The overdue discovery review sweep is on in production: functions.bicep sets " +
        "discoveryReviewNotifications__OverdueEnabled to 'true' in the settings every function app takes (#1777, Jon 24 Dec 2026).")]
    public void production_enables_the_overdue_review_sweep()
    {
        // Arrange
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory != null && !File.Exists(Path.Combine(directory.FullName, "RedditPodcastPoster.slnx")))
        {
            directory = directory.Parent;
        }

        var root = directory?.FullName ?? throw new InvalidOperationException("RedditPodcastPoster.slnx not found.");

        // Act
        var bicep = File.ReadAllText(Path.Combine(root, "Infrastructure", "functions.bicep")).ReplaceLineEndings("\n");

        // Assert
        bicep.Should().MatchRegex(@"discoveryReviewNotifications__OverdueEnabled: 'true'\n");
        bicep.Should().MatchRegex(@"var coreSettings\s*=\s*union\([^)]*\bdiscoveryReviewNotifications\b");
        bicep.Should().MatchRegex(@"var discoverySettings\s*=\s*union\([^)]*\bcoreSettings\b");
    }
}
