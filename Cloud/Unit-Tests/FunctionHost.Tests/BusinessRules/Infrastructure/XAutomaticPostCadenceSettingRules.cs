using System.Text.RegularExpressions;
using FluentAssertions;
using Xunit;

namespace FunctionHost.Tests.BusinessRules.Infrastructure;

public class XAutomaticPostCadenceSettingRules
{
    [Fact(DisplayName =
        "The hourly run posts at most one item to X: functions.bicep sets twitter__MaxPosts to 1 " +
        "in the settings every function app takes, because Jon wants no more than one automatic X post an hour (#2216).")]
    public void production_automatic_run_posts_one_item_to_x()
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
        bicep.Should().MatchRegex(@"twitter__MaxPosts: 1\n");
        Regex.Matches(bicep, "twitter__MaxPosts").Should().ContainSingle();
        bicep.Should().MatchRegex(@"var coreSettings\s*=\s*union\([^)]*\btwitter\b");
        bicep.Should().MatchRegex(@"var indexerSettings\s*=\s*union\([^)]*\bcoreSettings\b");
    }
}
