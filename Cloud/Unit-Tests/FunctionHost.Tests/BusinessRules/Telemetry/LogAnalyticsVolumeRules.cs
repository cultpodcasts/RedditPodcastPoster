using System.Net;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using Api.Configuration;
using Api.Controllers;
using Api.Factories;
using Azure.Diagnostics;
using FluentAssertions;
using FunctionHost.Tests.Api;
using Microsoft.Azure.Functions.Worker.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Moq;
using Moq.AutoMock;
using RedditPodcastPoster.Auth0.Validators;
using Xunit;

namespace FunctionHost.Tests.BusinessRules.Telemetry;

public class LogAnalyticsVolumeRules
{
    private readonly AutoMocker _mocker = new();

    [Fact(DisplayName =
        "Noting that a request carries an Authorization header is a Debug line, because it is written for nearly " +
        "every request and counts against the workspace's daily cap (#2115).")]
    public async Task the_authorization_header_line_is_debug()
    {
        // Arrange
        _mocker.Use(Options.Create(new HostingOptions { TestMode = false, UserRoles = [] }));
        var logger = _mocker.GetMock<ILogger<ClientPrincipalFactory>>();
        var lines = Capture(logger.As<ILogger>());
        var (request, _) = HttpTestHelpers.CreateRequestResponse("GET");
        var headers = new HttpHeadersCollection { { "Authorization", $"Bearer {Guid.NewGuid():N}" } };
        request.Setup(r => r.Headers).Returns(headers);
        var sut = _mocker.CreateInstance<ClientPrincipalFactory>();

        // Act
        await sut.CreateAsync(request.Object);

        // Assert
        lines.Should().ContainSingle(x => x.Message.Contains("Has Authorization header."))
            .Which.Level.Should().Be(LogLevel.Debug);
    }

    [Theory(DisplayName =
        "The discovery routes write their request line at Debug, because they are polled and the lines counted " +
        "against the daily cap (#2115).")]
    [InlineData(typeof(DiscoveryCurationController))]
    [InlineData(typeof(DiscoveryScheduleController))]
    [InlineData(typeof(DiscoverySubmissionsController))]
    public void discovery_routes_write_their_request_line_at_debug(Type controller)
    {
        // Arrange
        var sut = RuntimeHelpers.GetUninitializedObject(controller);
        var level = typeof(global::Api.BaseHttpFunction).GetProperty(
            "RequestLineLevel",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;

        // Act
        var actual = level.GetValue(sut);

        // Assert
        actual.Should().Be(LogLevel.Debug);
    }

    [Fact(DisplayName =
        "Both memory probe lines are Warning, so an invocation killed before it ends, for example out of memory, " +
        "still leaves a record naming the function (#1949, #2115).")]
    public void both_probe_lines_are_warnings()
    {
        // Arrange
        var logger = _mocker.GetMock<ILogger>();
        var lines = Capture(logger);

        // Act
        new MemoryProbeSession(logger.Object, "probe", Guid.NewGuid().ToString("N")).End();

        // Assert
        lines.Should().HaveCount(2).And.OnlyContain(x => x.Level == LogLevel.Warning);
    }

    [Theory(DisplayName =
        "The Api and Discovery hosts keep their start-up lines only from Warning; the Indexer host keeps them, " +
        "because the indexing investigation queries read them (#2115).")]
    [InlineData("Api", "Warning")]
    [InlineData("Discovery", "Warning")]
    [InlineData("Indexer", "Information")]
    public void host_start_up_lines(string app, string expected)
    {
        // Arrange
        using var document = JsonDocument.Parse(ReadRepoFile("Cloud", app, "host.json"));

        // Act
        var level = document.RootElement.GetProperty("logging").GetProperty("logLevel")
            .GetProperty("Host.Startup").GetString();

        // Assert
        level.Should().Be(expected);
    }

    [Fact(DisplayName = "No deployment template exports the Cosmos DB account's requests to Log Analytics (#2198).")]
    public void cosmos_requests_are_not_exported()
    {
        // Arrange
        var templates = Directory.GetFiles(RepoPath("Infrastructure"), "*.bicep", SearchOption.AllDirectories);

        // Act
        var exporting = templates.Where(x => File.ReadAllText(x).Contains("DataPlaneRequests")).ToArray();

        // Assert
        templates.Should().NotBeEmpty();
        exporting.Should().BeEmpty();
    }

    [Theory(DisplayName =
        "The workspace drops the runtime metrics and process counters the Functions host sends before they are " +
        "ingested, so they do not count against the daily cap (#2115).")]
    [InlineData("'Microsoft-Table-AppMetrics'")]
    [InlineData("where Name !startswith \"dotnet.\"")]
    [InlineData("where Name !startswith \"process.\"")]
    [InlineData("where Name !startswith \"kestrel.\"")]
    [InlineData("where Name !startswith \"aspnetcore.\"")]
    [InlineData("where Name !startswith \"http.\"")]
    [InlineData("'Microsoft-Table-AppPerformanceCounters'")]
    [InlineData("source | where Category != \"Process\"")]
    [InlineData("defaultDataCollectionRuleResourceId: workspaceTransforms.id")]
    public void host_metrics_are_dropped_at_the_workspace(string expected)
    {
        // Arrange
        var main = ReadRepoFile("Infrastructure", "function-application-insights.bicep");

        // Act
        var transform = ReadRepoFile("Infrastructure", "log-analytics-workspace-transforms.bicep");

        // Assert
        main.Should().Contain("'log-analytics-workspace-transforms.bicep'");
        transform.Should().Contain(expected);
    }

    [Fact(DisplayName =
        "The workspace transformations use only operators Microsoft lists as supported in transformations, " +
        "because the bicep compile does not check them and a rejected one fails the provision (#2115).")]
    public void transformations_use_supported_operators()
    {
        // Arrange
        var transform = ReadRepoFile("Infrastructure", "log-analytics-workspace-transforms.bicep");
        var queries = Regex.Matches(transform, "transformKql: '([^']*)'").Select(x => x.Groups[1].Value).ToList();

        // Act
        var clauses = queries.SelectMany(x => x.Split(" | ")).ToList();

        // Assert
        queries.Should().HaveCount(2);
        clauses.Should().OnlyContain(x =>
            x == "source" || Regex.IsMatch(x, "^where [A-Za-z]+ (!startswith|!=) \"[A-Za-z.]+\"$"));
    }

    [Theory(DisplayName =
        "When the workspace reaches its daily cap and stops collecting, the alerts action group is emailed once: " +
        "the rule reads the workspace's over-quota record, does not repeat for six hours, and sends no " +
        "\"resolved\" message, because logging has not resumed (#2125).")]
    [InlineData("= if (enableAlerts) {")]
    [InlineData("query: '_LogOperation | where Category =~ \"Ingestion\" | where Detail contains \"OverQuota\"'")]
    [InlineData("logAnalyticsWorkspace.id")]
    [InlineData("monitoringActionGroup.id")]
    [InlineData("evaluationFrequency: 'PT15M'")]
    [InlineData("windowSize: 'PT1H'")]
    [InlineData("autoMitigate: false")]
    [InlineData("muteActionsDuration: 'PT6H'")]
    public void reaching_the_daily_cap_emails_the_alerts_group(string expected)
    {
        // Arrange
        var bicep = ReadRepoFile("Infrastructure", "functions.bicep").ReplaceLineEndings("\n");

        // Act
        var rule = Regex.Match(bicep, @"resource dailyCapReachedAlert [\s\S]*?\n\}\n").Value;

        // Assert
        rule.Should().Contain(expected);
    }

    private static List<(LogLevel Level, string Message)> Capture(Mock<ILogger> logger)
    {
        var lines = new List<(LogLevel Level, string Message)>();
        logger.Setup(x => x.Log(
                It.IsAny<LogLevel>(), It.IsAny<EventId>(), It.IsAny<It.IsAnyType>(), It.IsAny<Exception?>(),
                It.IsAny<Func<It.IsAnyType, Exception?, string>>()))
            .Callback((IInvocation call) =>
                lines.Add(((LogLevel)call.Arguments[0]!, Convert.ToString(call.Arguments[2])!)));
        return lines;
    }

    private static string ReadRepoFile(params string[] path) => File.ReadAllText(RepoPath(path));

    private static string RepoPath(params string[] path)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory != null && !File.Exists(Path.Combine(directory.FullName, "RedditPodcastPoster.slnx")))
        {
            directory = directory.Parent;
        }

        var root = directory?.FullName ?? throw new InvalidOperationException("RedditPodcastPoster.slnx not found.");
        return Path.Combine([root, .. path]);
    }
}
