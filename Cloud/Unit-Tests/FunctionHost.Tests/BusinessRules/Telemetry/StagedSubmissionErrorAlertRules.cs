using System.Text.RegularExpressions;
using FluentAssertions;
using Xunit;

namespace FunctionHost.Tests.BusinessRules.Telemetry;

/// <summary>#1687: staged submit errors after the <c>submitStaging</c> flip are emailed, not left in the logs.</summary>
public class StagedSubmissionErrorAlertRules
{
    [Theory(DisplayName =
        "errors while staging, committing, approving or converting staged submissions email the alerts action group " +
        "within the hour, whether logged as a trace or an exception")]
    [InlineData("= if (enableAlerts) {")]
    [InlineData("logAnalyticsWorkspace.id")]
    [InlineData("monitoringActionGroup.id")]
    [InlineData("evaluationFrequency: 'PT1H'")]
    [InlineData("windowSize: 'PT1H'")]
    [InlineData("autoMitigate: true")]
    [InlineData("union isfuzzy=true AppTraces, AppExceptions")]
    [InlineData("SeverityLevel >= 3")]
    [InlineData("OperationName startswith \"StagedSubmission\"")]
    [InlineData("Text startswith \"Staged commit \"")]
    [InlineData("Text startswith \"Bulk staged \"")]
    [InlineData("Text startswith \"Failure staging \"")]
    [InlineData("Text startswith \"Staged conversion failed\"")]
    public void staged_errors_email_the_alerts_group(string expected)
    {
        // Arrange
        var bicep = ReadRepoFile("Infrastructure", "functions.bicep").ReplaceLineEndings("\n");

        // Act
        var rule = Regex.Match(bicep, @"resource stagedSubmissionErrorAlert [\s\S]*?\n\}\n").Value;

        // Assert
        rule.Should().Contain(expected);
    }

    [Theory(DisplayName = "the staged error lines the alert looks for are the ones the code writes")]
    [InlineData("Class-Libraries/RedditPodcastPoster.UrlSubmission/Staging/StagedSubmissionCommitter.cs",
        "\"Staged commit {ChildId} failed after")]
    [InlineData("Class-Libraries/RedditPodcastPoster.UrlSubmission/Staging/StagedSubmissionCommitter.cs",
        "\"Staged commit {StagedSubmissionId}: URL {Url} was {Outcome}")]
    [InlineData("Class-Libraries/RedditPodcastPoster.UrlSubmission/Staging/StagedSubmissionBulkCommitter.cs",
        "\"Bulk staged commit failed")]
    [InlineData("Class-Libraries/RedditPodcastPoster.UrlSubmission/Staging/StagedSubmissionBulkCommitter.cs",
        "\"Bulk staged approve failed")]
    [InlineData("Cloud/Api/Services/Discovery/DiscoveryCurationSubmitService.cs",
        "\"Failure staging a supervised discovery submit.\"")]
    [InlineData("Cloud/Api/Services/Discovery/DiscoveryCurationSubmitService.cs",
        "\"Failure staging discovery-result")]
    public void staged_error_lines_match_the_alert(string source, string line)
    {
        // Arrange
        var code = ReadRepoFile(source.Split('/'));

        // Act
        var written = code.Contains(line);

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
