using System.Linq.Expressions;
using EpisodeLanguageRedetectReport;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Moq;
using Moq.AutoMock;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.Models.Episodes;
using RedditPodcastPoster.Models.Podcasts;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using RedditPodcastPoster.UrlSubmission.Languages;
using Xunit;

namespace EpisodeLanguageRedetectReport.Tests.BusinessRules;

public class LanguageRedetectReportRules
{
    private readonly DomainTestFixture _fixture = new();
    private readonly AutoMocker _mocker = new();
    private readonly Podcast _podcast;

    public LanguageRedetectReportRules()
    {
        _podcast = _fixture.CreatePodcast(p => p.Language = "sw");
        _mocker.GetMock<IPodcastRepository>()
            .Setup(r => r.GetAllBy(It.IsAny<Expression<Func<Podcast, bool>>>()))
            .Returns(new[] { _podcast }.ToAsyncEnumerable());
        GivenEpisodes();
        GivenDetection(null);
    }

    private void GivenEpisodes(params EpisodeLanguageRow[] rows) =>
        _mocker.GetMock<IEpisodeRepository>()
            .Setup(r => r.GetByPodcastId(_podcast.Id, It.IsAny<Expression<Func<Episode, bool>>>(),
                It.IsAny<Expression<Func<Episode, EpisodeLanguageRow>>>()))
            .Returns(rows.ToAsyncEnumerable());

    private void GivenDetection(string? code) =>
        _mocker.GetMock<ICatalogueLanguageDetector>()
            .Setup(d => d.Detect(It.IsAny<CatalogueLanguageTexts>()))
            .Returns(new CatalogueLanguageDetection(code, code,
                code is null ? [] : [new CatalogueLanguageSignal("episodeTitle", "Episode title", "x", $"Matched {code} words: a, b")]));

    private static EpisodeLanguageRow Row(string? language) =>
        new() { Id = Guid.NewGuid(), Title = "Title " + Guid.NewGuid(), Description = "d", Language = language };

    private async Task<(int Exit, string Report)> Run(Action<LanguageRedetectRequest>? customise = null)
    {
        var request = new LanguageRedetectRequest();
        customise?.Invoke(request);
        var sut = _mocker.CreateInstance<LanguageRedetectReportProcessor>();
        var output = new StringWriter();
        var exit = await sut.Run(request, output);
        return (exit, output.ToString());
    }

    [Fact(DisplayName =
        "The report never writes: no episode or podcast is saved, deleted or replaced, because slice A is a " +
        "read-only report and re-categorisation is a later reviewed apply.")]
    public async Task report_never_writes_anything()
    {
        // Arrange
        GivenEpisodes(Row(null), Row("sw"));
        GivenDetection("sw");

        // Act
        var (exit, report) = await Run();

        // Assert
        exit.Should().Be(0);
        report.Should().Contain("READ-ONLY");
        var episodes = _mocker.GetMock<IEpisodeRepository>();
        episodes.Verify(r => r.Save(It.IsAny<Episode>()), Times.Never);
        episodes.Verify(r => r.Save(It.IsAny<IEnumerable<Episode>>()), Times.Never);
        episodes.Verify(r => r.Delete(It.IsAny<Guid>(), It.IsAny<Guid>()), Times.Never);
        episodes.Verify(r => r.DeleteMany(It.IsAny<Guid>(), It.IsAny<IReadOnlyCollection<Episode>>()), Times.Never);
        episodes.Verify(r => r.TryReplace(It.IsAny<Episode>(), It.IsAny<string>()), Times.Never);
        var podcasts = _mocker.GetMock<IPodcastRepository>();
        podcasts.Verify(r => r.Save(It.IsAny<Podcast>()), Times.Never);
        podcasts.Verify(r => r.Delete(It.IsAny<Guid>()), Times.Never);
    }

    [Fact(DisplayName =
        "A null stored language is reported as English and is never coalesced to the podcast default, because " +
        "Episode.Language null means English.")]
    public async Task null_stored_language_is_english_not_the_podcast_default()
    {
        // Arrange
        GivenEpisodes(Row(null));
        GivenDetection("sw");

        // Act
        var (_, report) = await Run();

        // Assert
        report.Should().Contain("stored en (null = English)");
        report.Should().Contain("[disagree]");
        report.Should().NotContain("stored sw");
    }

    [Fact(DisplayName =
        "A null detection is reported as undetected and never as a mismatch, because null means English or not confident.")]
    public async Task null_detection_is_undetected_not_a_mismatch()
    {
        // Arrange
        GivenEpisodes(Row("sw"));
        GivenDetection(null);

        // Act
        var (_, report) = await Run(r => r.IncludeAll = true);

        // Assert
        report.Should().Contain("[undetected]");
        report.Should().Contain("detected undetected");
        report.Should().Contain("disagree 0");
    }

    [Fact(DisplayName =
        "A disagreement on a language without a native-reviewed word list is labelled unreviewed, because that " +
        "detection is not authoritative.")]
    public async Task unreviewed_language_detection_is_labelled_unreviewed()
    {
        // Arrange
        GivenEpisodes(Row(null));
        GivenDetection("tn");

        // Act
        var (_, report) = await Run();

        // Assert
        report.Should().Contain("[disagree, unreviewed]");
        report.Should().Contain("UNREVIEWED word list");
    }

    [Fact(DisplayName =
        "The unreviewed set is a request option, not code, because Jon changes it when a list is reviewed.")]
    public async Task unreviewed_set_is_parameterised()
    {
        // Arrange
        GivenEpisodes(Row(null));
        GivenDetection("tn");

        // Act
        var (_, report) = await Run(r => r.UnreviewedLanguages = ["xx"]);

        // Assert
        report.Should().Contain("[disagree]");
        report.Should().NotContain("UNREVIEWED word list");
    }

    [Fact(DisplayName =
        "A matching stored and detected language is an agreement, because only differences are for review.")]
    public async Task matching_language_agrees()
    {
        // Arrange
        GivenEpisodes(Row("sw"));
        GivenDetection("sw");

        // Act
        var (_, report) = await Run();

        // Assert
        report.Should().Contain("agree 1; disagree 0");
    }

    [Fact(DisplayName =
        "Reading stops at the per-podcast cap and says so, because the read volume must be bounded.")]
    public async Task reading_is_capped_per_podcast()
    {
        // Arrange
        GivenEpisodes(Row(null), Row(null), Row(null));

        // Act
        var (_, report) = await Run(r => r.MaxEpisodesPerPodcast = 2);

        // Assert
        report.Should().Contain("episodes 2 (CAPPED");
    }

    [Fact(DisplayName =
        "A named podcast that matches nothing yields a non-zero exit and no episode read, because a typo must not " +
        "silently report on everything.")]
    public async Task unmatched_podcast_filter_reads_nothing()
    {
        // Arrange
        _mocker.GetMock<IPodcastRepository>()
            .Setup(r => r.GetAllBy(It.IsAny<Expression<Func<Podcast, bool>>>()))
            .Returns(Array.Empty<Podcast>().ToAsyncEnumerable());

        // Act
        var (exit, report) = await Run(r => r.Podcasts = ["nope"]);

        // Assert
        exit.Should().Be(LanguageRedetectReportProcessor.ExitNoPodcastResolved);
        report.Should().Contain("No podcast named or keyed 'nope'");
    }

    [Fact(DisplayName =
        "The console registers no search, D1, shortener, posting or catalogue-lookup service, because the report " +
        "has no way to write to them and a later registration must break this rule.")]
    public void console_registers_no_writer_services()
    {
        // Arrange
        var services = new ServiceCollection();
        string[] forbidden =
        [
            "EntitySearchIndexer", "D1Search", "UrlShortening", "SocialPosting", "Twitter", "Bluesky",
            "RedditPodcastPoster.Reddit", "EpisodeLookup", "PodcastServices.Spotify", "PodcastServices.Apple", "PodcastServices.YouTube", "ContentPublisher", "Cloudflare",
            "RedditPodcastPoster.Search"
        ];

        // Act
        services.AddEpisodeLanguageRedetectReportConsoleServices();

        // Assert
        var offenders = services
            .SelectMany(d => new[] { d.ServiceType, d.ImplementationType }.Where(t => t is not null).Select(t => t!))
            .Select(t => t.Namespace ?? string.Empty)
            .Where(name => forbidden.Any(name.Contains))
            .Distinct()
            .ToArray();
        offenders.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "The processor depends on exactly the two repositories (read only in use), the detector and a logger, " +
        "because any added dependency could be a write path and must be reviewed.")]
    public void processor_constructor_dependencies_are_pinned()
    {
        // Arrange
        var constructor = typeof(LanguageRedetectReportProcessor).GetConstructors().Should().ContainSingle().Subject;

        // Act
        var dependencies = constructor.GetParameters().Select(p => p.ParameterType).ToArray();

        // Assert
        dependencies.Should().BeEquivalentTo(
        [
            typeof(IPodcastRepository), typeof(IEpisodeRepository), typeof(ICatalogueLanguageDetector),
            typeof(ILogger<LanguageRedetectReportProcessor>)
        ]);
    }
}
