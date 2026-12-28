using FluentAssertions;
using Moq;
using Moq.AutoMock;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.HboMax.Episodes;
using RedditPodcastPoster.Models.TvShows;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;

namespace TvShowEpisodeLinks.Tests.BusinessRules;

/// <summary>#1811: the console is a dry run unless <c>--apply</c> is given.</summary>
public class TvShowEpisodeLinksProcessorRules
{
    private readonly DomainTestFixture _fixture = new();
    private readonly AutoMocker _mocker = new();
    private readonly TvShow _show;
    private readonly HboMaxLinkPlan _plan;

    public TvShowEpisodeLinksProcessorRules()
    {
        _show = new TvShow(_fixture.CreateTitle());
        _plan = new HboMaxLinkPlan(_show, HboMaxLinkPlanStatus.Planned, null, [], 0, [], [], [], []);
        _mocker.GetMock<ITvShowRepository>().Setup(x => x.GetTvShow(_show.Id)).ReturnsAsync(_show);
        _mocker.GetMock<IHboMaxEpisodeLinkResolver>()
            .Setup(x => x.Plan(_show, It.IsAny<CancellationToken>()))
            .ReturnsAsync(_plan);
    }

    private Task<int> Run(bool apply) => _mocker.CreateInstance<Processor>().Process(
        new TvShowEpisodeLinksRequest { TvShowId = _show.Id, Apply = apply }, CancellationToken.None);

    [Fact(DisplayName = "Without --apply the links are planned and nothing is applied.")]
    public async Task dry_run_applies_nothing()
    {
        // Arrange
        var apply = false;

        // Act
        var exit = await Run(apply);

        // Assert
        exit.Should().Be(0);
        _mocker.GetMock<IHboMaxEpisodeLinkResolver>().Verify(
            x => x.Apply(It.IsAny<HboMaxLinkPlan>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact(DisplayName = "With --apply the planned links are applied.")]
    public async Task apply_applies_the_plan()
    {
        // Arrange
        _mocker.GetMock<IHboMaxEpisodeLinkResolver>()
            .Setup(x => x.Apply(_plan, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new HboMaxLinkApplyResult(0, 0, 0));

        // Act
        var exit = await Run(apply: true);

        // Assert
        exit.Should().Be(0);
        _mocker.GetMock<IHboMaxEpisodeLinkResolver>().Verify(
            x => x.Apply(_plan, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact(DisplayName = "A refused apply is reported as a failure.")]
    public async Task refused_apply_fails()
    {
        // Arrange
        _mocker.GetMock<IHboMaxEpisodeLinkResolver>()
            .Setup(x => x.Apply(_plan, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new HboMaxLinkApplyResult(0, 0, 0, _fixture.CreateTitle()));

        // Act
        var exit = await Run(apply: true);

        // Assert
        exit.Should().Be(2);
    }
}
