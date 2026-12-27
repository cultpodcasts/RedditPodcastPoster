using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using RedditPodcastPoster.PodcastServices.YouTube.Thumbnails;
using RemovedContentReport;
using Xunit;

namespace RemovedContentReport.Tests.BusinessRules;

public class RemovedContentReportStructureRules
{
    private static readonly string[] ForbiddenNamespaceParts =
    [
        "EntitySearchIndexer", "D1Search", "UrlShortening", "SocialPosting", "Twitter", "Bluesky", "RedditPodcastPoster.Reddit",
        "ContentPublisher", "Cloudflare",
        "RedditPodcastPoster.Search"
    ];

    [Fact(DisplayName =
        "The console registers no search, D1, shortener, posting or catalogue-lookup service (by namespace; the " +
        "write-capable Cosmos repositories from AddRepositories remain), because the " +
        "report has no way to write to them and a later registration must break this rule.")]
    public void console_registers_no_writer_services()
    {
        // Arrange
        var services = new ServiceCollection();

        // Act
        services.AddRemovedContentReportConsoleServices();

        // Assert
        var offenders = services
            .SelectMany(d => new[] { d.ServiceType, d.ImplementationType }.Where(t => t is not null).Select(t => t!))
            .Select(t => t.Namespace ?? string.Empty)
            .Where(name => ForbiddenNamespaceParts.Any(name.Contains))
            .Distinct()
            .ToArray();
        offenders.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "From the lookup, Spotify and Apple code the console registers only the exists-by-id check and the clients " +
        "it needs, because a resolver, enricher or lookup executor could search, classify or record.")]
    public void console_registers_only_the_existence_check_from_catalogue_code()
    {
        // Arrange
        var services = new ServiceCollection();

        // Act
        services.AddRemovedContentReportConsoleServices();

        // Assert
        var names = services
            .SelectMany(d => new[] { d.ServiceType, d.ImplementationType }.Where(t => t is not null).Select(t => t!))
            .Where(t => new[] { "EpisodeLookup", "PodcastServices.Spotify", "PodcastServices.Apple" }
                .Any((t.Namespace ?? string.Empty).Contains))
            .Select(t => t.Name)
            .Distinct()
            .ToArray();
        names.Should().BeSubsetOf(
        [
            "ICatalogueExistenceCheck", "CatalogueExistenceCheck", "ICatalogueExistenceSource",
            "SpotifyEpisodeExistenceSource", "AppleEpisodeExistenceSource", "ICatalogueRequestGuard",
            "CatalogueRequestGuard", "ISpotifyClientWrapper", "SpotifyClientWrapper", "ISpotifyClientFactory",
            "SpotifyClientFactory", "ISpotifyClientConfigFactory", "SpotifyClientConfigFactory",
            "IAppleBearerTokenProvider", "AppleBearerTokenProvider", "IApplePodcastHttpClientFactory",
            "ApplePodcastHttpClientFactory"
        ]);
    }

    [Fact(DisplayName =
        "The processor depends on exactly the series and item repositories (read only in use), the YouTube reader, the " +
        "thumbnail probe, the existence check and a logger, because any added dependency could be a write path and must be reviewed.")]
    public void processor_constructor_dependencies_are_pinned()
    {
        // Arrange
        var constructor = typeof(RemovedContentReportProcessor).GetConstructors().Should().ContainSingle().Subject;

        // Act
        var dependencies = constructor.GetParameters().Select(p => p.ParameterType).ToArray();

        // Assert
        dependencies.Should().BeEquivalentTo(
        [
            typeof(IPodcastRepository),
            typeof(IEpisodeRepository),
            typeof(ITvShowRepository),
            typeof(ITvShowEpisodeRepository),
            typeof(INewsOrganisationRepository),
            typeof(INewsShowRepository),
            typeof(INewsReportRepository),
            typeof(IYouTubeVideoStatusReader),
            typeof(IYouTubeThumbnailResolver),
            typeof(RedditPodcastPoster.EpisodeLookup.Existence.ICatalogueExistenceCheck),
            typeof(ILogger<RemovedContentReportProcessor>)
        ]);
    }
}
