using System.Text.Json;
using Azure;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using RedditPodcastPoster.EdgeApi.Heroes;
using RedditPodcastPoster.PodcastServices.Abstractions.Heroes;
using Xunit;

namespace FunctionHost.Tests.BusinessRules.Telemetry;

public class HeroAutoPromoteLogLevelRules
{
    private static ILoggerFactory CreateLoggerFactory()
    {
        var services = new ServiceCollection();
        services.AddLogging(logging =>
        {
            logging.SetMinimumLevel(LogLevel.Trace);
            logging.AddProvider(new NullSinkLoggerProvider());
            ApplicationLogLevels.Configure(logging);
        });
        return services.BuildServiceProvider().GetRequiredService<ILoggerFactory>();
    }

    [Theory(DisplayName =
        "The hero auto-promote loggers log at Information in the worker filter, because the skip, attempt and posted " +
        "lines are the only record of why an episode was or was not starred (#1923).")]
    [InlineData(typeof(HeroAutoPromote))]
    [InlineData(typeof(EdgeHeroEpisodePromoter))]
    public void hero_auto_promote_categories_log_at_information(Type loggerType)
    {
        // Arrange
        using var factory = CreateLoggerFactory();

        // Act
        var logger = factory.CreateLogger(loggerType.FullName!);

        // Assert
        logger.IsEnabled(LogLevel.Information).Should().BeTrue();
        logger.IsEnabled(LogLevel.Debug).Should().BeFalse();
    }

    [Fact(DisplayName =
        "The hero auto-promote category stays under the Heroes namespaces the host.json overrides name, because the " +
        "override matches by namespace prefix.")]
    public void hero_auto_promote_marker_lives_in_the_heroes_namespace()
    {
        // Arrange / Act / Assert
        typeof(HeroAutoPromote).FullName.Should().StartWith(ApplicationLogLevels.HeroAutoPromoteCategory + ".");
        typeof(EdgeHeroEpisodePromoter).FullName.Should().StartWith(ApplicationLogLevels.EdgeHeroesCategory + ".");
    }

    [Fact(DisplayName =
        "Other RedditPodcastPoster categories stay at Warning when the hero overrides are added, because the hero " +
        "overrides must not open the high-volume PodcastUpdater or ApiClient Information lines.")]
    public void hero_overrides_do_not_open_neighbouring_categories()
    {
        // Arrange
        using var factory = CreateLoggerFactory();

        // Act
        var updater = factory.CreateLogger("RedditPodcastPoster.PodcastServices.Updaters.PodcastUpdater");
        var apiClient = factory.CreateLogger("RedditPodcastPoster.EdgeApi.Clients.ApiClient");

        // Assert
        updater.IsEnabled(LogLevel.Information).Should().BeFalse();
        apiClient.IsEnabled(LogLevel.Information).Should().BeFalse();
    }

    [Theory(DisplayName =
        "Every function app that registers the edge hero promoter (Indexer and Api) sets both Heroes logger " +
        "categories to Information in host.json, because the more specific category overrides the RedditPodcastPoster " +
        "Warning and the Hero auto-promote lines must reach App Insights.")]
    [InlineData("Indexer")]
    [InlineData("Api")]
    public void host_json_keeps_the_hero_auto_promote_loggers_at_information(string functionApp)
    {
        // Arrange
        var hostJson = Path.Combine(FindRepoRoot(), "Cloud", functionApp, "host.json");

        // Act
        using var document = JsonDocument.Parse(File.ReadAllText(hostJson));
        var logLevel = document.RootElement.GetProperty("logging").GetProperty("logLevel");

        // Assert
        logLevel.GetProperty(ApplicationLogLevels.HeroAutoPromoteCategory).GetString().Should().Be("Information");
        logLevel.GetProperty(ApplicationLogLevels.EdgeHeroesCategory).GetString().Should().Be("Information");
        logLevel.GetProperty("RedditPodcastPoster").GetString().Should().Be("Warning");
    }

    private static string FindRepoRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory != null && !File.Exists(Path.Combine(directory.FullName, "RedditPodcastPoster.slnx")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName ?? throw new InvalidOperationException("RedditPodcastPoster.slnx not found above the test output.");
    }

    /// <summary>A provider is needed for filter rules to apply; it records nothing.</summary>
    private sealed class NullSinkLoggerProvider : ILoggerProvider
    {
        public ILogger CreateLogger(string categoryName) => new NullSinkLogger();

        void IDisposable.Dispose()
        {
        }

        private sealed class NullSinkLogger : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => true;

            void ILogger.Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
                Func<TState, Exception?, string> formatter)
            {
            }
        }
    }
}
