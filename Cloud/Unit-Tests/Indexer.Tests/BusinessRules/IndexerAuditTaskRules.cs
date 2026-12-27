using System.Reflection;
using FluentAssertions;
using Indexer;
using Microsoft.Azure.Functions.Worker;
using Moq;
using Moq.AutoMock;
using RedditPodcastPoster.Persistence.Abstractions.Auditing;
using Xunit;

namespace Indexer.Tests.BusinessRules;

/// <summary>Every Indexer function that writes playables writes under a task name (#1937, decision D5).</summary>
public class IndexerAuditTaskRules
{
    /// <summary>These write no episode, TV episode, news report or film.</summary>
    private static readonly string[] WriteNoPlayables =
    [
        "D1SearchReconcile", "HalfHourly", "HalfHourlyOrchestration", "Hourly", "HourlyCatchUp", "HourlyOrchestration",
        "IndexIdProvider", "LoadRecentCandidates", "Poster", "Publisher", "SearchSuggestionsPublish", "SitemapPublish",
        "YouTubeQuotaReport"
    ];

    private readonly AutoMocker _mocker = new();

    [Fact(DisplayName =
        "Every Indexer function either has an audit task or is listed as writing no playables, and not both.")]
    public void every_function_is_accounted_for()
    {
        // Arrange
        var functions = typeof(AuditActorMiddleware).Assembly.GetTypes()
            .SelectMany(x => x.GetMethods())
            .Select(x => x.GetCustomAttribute<FunctionAttribute>()?.Name)
            .OfType<string>()
            .ToList();

        // Act
        var accounted = AuditActorMiddleware.TaskByFunction.Keys.Concat(WriteNoPlayables).ToList();

        // Assert
        functions.Should().BeEquivalentTo(accounted);
    }

    [Theory(DisplayName = "A function runs under its audit task; one that writes no playables sets none.")]
    [InlineData("Categoriser", AuditTaskNames.YouTubeCategoriser)]
    [InlineData("Publisher", null)]
    [InlineData("Poster", null)]
    public async Task function_runs_under_its_task(string function, string? task)
    {
        // Arrange
        var definition = _mocker.GetMock<FunctionDefinition>();
        definition.SetupGet(x => x.Name).Returns(function);
        var context = _mocker.GetMock<FunctionContext>();
        context.SetupGet(x => x.FunctionDefinition).Returns(definition.Object);
        var accessor = new AuditActorAccessor("Indexer");
        string? during = "not run";

        // Act
        await new AuditActorMiddleware().Invoke(context.Object, _ =>
        {
            during = accessor.Current?.Task;
            return Task.CompletedTask;
        });

        // Assert
        during.Should().Be(task);
        accessor.Current.Should().BeNull();
    }
}
