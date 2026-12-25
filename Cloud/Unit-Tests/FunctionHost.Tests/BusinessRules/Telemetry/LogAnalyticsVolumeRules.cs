using System.Net;
using System.Runtime.CompilerServices;
using System.Text.Json;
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
        "The memory probe's start line is Debug: the complete line carries the peak and every change since the " +
        "start, so only one probe line per request is kept (#2115, #1949).")]
    public void only_the_probes_complete_line_is_kept()
    {
        // Arrange
        var logger = _mocker.GetMock<ILogger>();
        var lines = Capture(logger);

        // Act
        new MemoryProbeSession(logger.Object, "probe", Guid.NewGuid().ToString("N")).End();

        // Assert
        lines.Where(x => x.Level >= LogLevel.Information)
            .Should().ContainSingle().Which.Message.Should().StartWith("MemoryProbe.Complete");
        lines.Where(x => x.Level == LogLevel.Debug)
            .Should().ContainSingle().Which.Message.Should().StartWith("MemoryProbe.Start");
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

    [Fact(DisplayName =
        "The temporary Cosmos diagnostics export is off in the template unless someone turns it on (#2115).")]
    public void cosmos_diagnostics_export_is_off()
    {
        // Arrange
        var bicep = ReadRepoFile("Infrastructure", "cosmos-db-diagnostics.bicep");

        // Act
        var offByDefault = bicep.Contains("param enableDiagnostics bool = false");

        // Assert
        offByDefault.Should().BeTrue();
    }

    [Theory(DisplayName =
        "The workspace drops the runtime metrics and process counters the Functions host sends before they are " +
        "ingested, so they do not count against the daily cap (#2115).")]
    [InlineData("'Microsoft-Table-AppMetrics'")]
    [InlineData("Name startswith \"dotnet.\"")]
    [InlineData("Name startswith \"process.\"")]
    [InlineData("Name startswith \"kestrel.\"")]
    [InlineData("Name startswith \"aspnetcore.\"")]
    [InlineData("Name startswith \"http.\"")]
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
