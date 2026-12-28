using System.Text.RegularExpressions;
using FluentAssertions;
using Xunit;

namespace FunctionHost.Tests.BusinessRules.Telemetry;

public class XPostingRefusedAlertRules
{
    private const string RefusalLine = "X credits depleted";

    [Theory(DisplayName =
        "When X refuses posts because credits have run out or the account is usage-capped, the alerts action group " +
        "is emailed within the hour and once for the whole episode: the alert stays fired while the hourly refusals " +
        "go on, instead of sending one each hour (#2217).")]
    [InlineData("= if (enableAlerts) {")]
    [InlineData("logAnalyticsWorkspace.id")]
    [InlineData("monitoringActionGroup.id")]
    [InlineData("evaluationFrequency: 'PT1H'")]
    [InlineData("windowSize: 'PT6H'")]
    [InlineData("autoMitigate: true")]
    [InlineData("AppTraces | where Message startswith \"X credits depleted\"")]
    [InlineData("or tostring(Properties.Reason) startswith \"X credits depleted\"")]
    public void refusal_emails_the_alerts_group(string expected)
    {
        // Arrange
        var bicep = ReadRepoFile("Infrastructure", "functions.bicep").ReplaceLineEndings("\n");

        // Act
        var rule = Regex.Match(bicep, @"resource xPostingRefusedAlert [\s\S]*?\n\}\n").Value;

        // Assert
        rule.Should().Contain(expected);
    }

    [Theory(DisplayName =
        "Every place that reports a refusal for credits writes the words the alert looks for, for the scheduled " +
        "run and for a manual post (#2217).")]
    [InlineData("Class-Libraries/RedditPodcastPoster.Twitter/Posters/Tweeter.cs")]
    [InlineData("Cloud/Api/Services/Episodes/EpisodePublishService.cs")]
    public void refusal_lines_match_the_alert(string source)
    {
        // Arrange
        var code = ReadRepoFile(source.Split('/'));

        // Act
        var written = code.Contains($"\"{RefusalLine} (402");

        // Assert
        written.Should().BeTrue();
    }

    private static string ReadRepoFile(params string[] path)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory != null && !File.Exists(Path.Combine(directory.FullName, "RedditPodcastPoster.slnx")))
        {
            directory = directory.Parent;
        }

        var root = directory?.FullName ?? throw new InvalidOperationException("RedditPodcastPoster.slnx not found.");
        return File.ReadAllText(Path.Combine([root, .. path]));
    }
}
