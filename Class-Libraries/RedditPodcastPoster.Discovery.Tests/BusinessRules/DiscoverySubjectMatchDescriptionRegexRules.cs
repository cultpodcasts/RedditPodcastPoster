using AutoFixture;
using FluentAssertions;
using Moq;
using Moq.AutoMock;
using RedditPodcastPoster.Discovery.Adapters;
using RedditPodcastPoster.Discovery.Enrichers;
using RedditPodcastPoster.Discovery.Models;
using RedditPodcastPoster.Models.Discovery;
using RedditPodcastPoster.Models.Episodes;
using RedditPodcastPoster.Models.Subjects;
using RedditPodcastPoster.PodcastServices.Abstractions.Models;
using RedditPodcastPoster.Subjects.Matching;
using RedditPodcastPoster.Subjects.Models;
using Podcast = RedditPodcastPoster.Models.Podcasts.Podcast;

namespace RedditPodcastPoster.Discovery.Tests.BusinessRules;

public class DiscoverySubjectMatchDescriptionRegexRules
{
    private readonly Fixture _fixture = new();
    private readonly AutoMocker _mocker = new();
    private SubjectEnrichmentOptions? _capturedOptions;

    public DiscoverySubjectMatchDescriptionRegexRules()
    {
        _mocker.GetMock<ISubjectMatcher>()
            .Setup(x => x.MatchSubjects(It.IsAny<Episode>(), It.IsAny<SubjectEnrichmentOptions>()))
            .Callback<Episode, SubjectEnrichmentOptions?>((_, options) => _capturedOptions = options)
            .ReturnsAsync((IList<SubjectMatch>)[]);
    }

    private EpisodeResult CreateEpisodeResult() =>
        new(_fixture.Create<string>(), _fixture.Create<DateTime>(), _fixture.Create<string>(),
            _fixture.Create<string>(), null, _fixture.Create<string>(), _fixture.Create<string>(),
            DiscoverService.YouTube);

    [Fact(DisplayName =
        "When discovery matches subjects for a result whose podcast has a DescriptionRegex, the matcher is given that regex and the podcast name so the trimmed description is matched, not the promo boilerplate.")]
    public async Task podcast_description_regex_is_passed_to_subject_matching()
    {
        // Arrange
        var regex = @"^(?<body>.*?)\s*About Me.*$";
        var name = _fixture.Create<string>();
        var enriched = new EnrichedEpisodeResult(CreateEpisodeResult(),
            [new PodcastResult(_fixture.Create<Guid>(), false, descriptionRegex: regex, podcastName: name)]);
        var sut = _mocker.CreateInstance<EnrichedEpisodeResultAdapter>();

        // Act
        await sut.ToDiscoveryResult(enriched);

        // Assert
        _capturedOptions.Should().NotBeNull();
        _capturedOptions!.DescriptionRegex.Should().Be(regex);
        _capturedOptions.PodcastName.Should().Be(name);
    }

    [Fact(DisplayName =
        "When no matched podcast has a DescriptionRegex, discovery subject matching runs on the full description (no regex options).")]
    public async Task no_regex_means_full_description_matching()
    {
        // Arrange
        var enriched = new EnrichedEpisodeResult(CreateEpisodeResult(),
            [new PodcastResult(_fixture.Create<Guid>(), false)]);
        var sut = _mocker.CreateInstance<EnrichedEpisodeResultAdapter>();

        // Act
        await sut.ToDiscoveryResult(enriched);

        // Assert
        _capturedOptions.Should().BeNull();
    }

    [Fact(DisplayName =
        "Applying the DescriptionRegex for subject matching never changes the description stored on the discovery result.")]
    public async Task stored_description_is_not_trimmed()
    {
        // Arrange
        var episodeResult = CreateEpisodeResult();
        var enriched = new EnrichedEpisodeResult(episodeResult,
            [new PodcastResult(_fixture.Create<Guid>(), false, descriptionRegex: @"^(?<body>.{1})")]);
        var sut = _mocker.CreateInstance<EnrichedEpisodeResultAdapter>();

        // Act
        var result = await sut.ToDiscoveryResult(enriched);

        // Assert
        result.Description.Should().Be(episodeResult.Description);
    }

    [Fact(DisplayName =
        "When discovery enriches an episode result with a matched podcast, the podcast's DescriptionRegex and name travel with its PodcastResult.")]
    public void enricher_carries_podcast_description_regex()
    {
        // Arrange
        var podcast = new Podcast()
        {
            Name = _fixture.Create<string>(),
            DescriptionRegex = _fixture.Create<string>()
        };

        // Act
        var enriched = new EpisodeResultEnricher().Enrich(CreateEpisodeResult(), [podcast]);

        // Assert
        enriched.PodcastResults.Should().ContainSingle(x =>
            x.DescriptionRegex == podcast.DescriptionRegex && x.PodcastName == podcast.Name);
    }
}
