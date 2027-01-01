using FluentAssertions;
using Moq;
using Moq.AutoMock;
using RedditPodcastPoster.DependencyInjection;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.Models.Episodes;
using RedditPodcastPoster.Models.Podcasts;
using RedditPodcastPoster.Subjects.Factories;
using RedditPodcastPoster.Text.TitleCasing;

namespace RedditPodcastPoster.Subjects.Tests.BusinessRules.Enrichment;

/// <summary>ADR 0008 S0b: the podcast pipeline takes the shared parent, not the standalone podcast kind.</summary>
public class PodcastKindPipelineRules
{
    private readonly DomainTestFixture _fixture = new();

    [Fact(DisplayName =
        "A podcast kind other than a standalone podcast is paired with its episodes and enriched by its own default subject, ignored subjects and description pattern, as a podcast is.")]
    public async Task Another_podcast_kind_goes_through_the_podcast_pipeline()
    {
        // Arrange
        var parent = new OtherPodcastKind
        {
            Id = _fixture.CreateGuid(),
            Name = _fixture.Create<string>(),
            DefaultSubject = _fixture.Create<string>(),
            IgnoredSubjects = [_fixture.Create<string>()],
            DescriptionRegex = _fixture.Create<string>()
        };
        var episode = _fixture.CreateSpotifyCatalogueEpisode();
        var mocker = new AutoMocker();
        var provider = mocker.GetMock<ITitleCasingRulesProvider>();
        provider
            .Setup(x => x.GetIgnoredSubjectsAsync(It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([]);
        var instance = mocker.GetMock<IAsyncInstance<ITitleCasingRulesProvider>>();
        instance.Setup(x => x.GetAsync(It.IsAny<CancellationToken>())).ReturnsAsync(provider.Object);
        var sut = mocker.CreateInstance<SubjectEnrichmentOptionsFactory>();

        // Act
        var pair = new PodcastEpisode(parent, episode);
        var options = await sut.CreateAsync(pair.Podcast, pair.Episode);

        // Assert
        pair.Podcast.Should().BeSameAs(parent);
        pair.IsCataloguePlayable.Should().BeFalse();
        options.DefaultSubject.Should().Be(parent.DefaultSubject);
        options.IgnoredSubjects.Should().Equal(parent.IgnoredSubjects);
        options.DescriptionRegex.Should().Be(parent.DescriptionRegex);
        options.PodcastName.Should().Be(parent.Name);
    }

    private sealed class OtherPodcastKind : PodcastBase;
}
