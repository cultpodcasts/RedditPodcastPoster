using FluentAssertions;
using Moq;
using Moq.AutoMock;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.HboMax.Episodes;
using RedditPodcastPoster.Models.Podcasts;
using RedditPodcastPoster.Models.Services;
using RedditPodcastPoster.Models.TvShows;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;

namespace RedditPodcastPoster.HboMax.Tests.BusinessRules;

/// <summary>#1811: HBO Max watch links are attached to a show's stored episodes, matched by title.</summary>
public class HboMaxEpisodeLinkResolverRules
{
    private readonly DomainTestFixture _fixture = new();
    private readonly AutoMocker _mocker = new();
    private readonly TvShow _show;
    private readonly List<TvShowEpisode> _stored = [];
    private readonly List<HboMaxListedEpisode> _listed = [];

    public HboMaxEpisodeLinkResolverRules()
    {
        _show = new TvShow(_fixture.CreateTitle())
        {
            Services = new Dictionary<string, ServiceLink>
            {
                [HboMaxEpisodeLinkResolver.ServiceKey] = new() { Url = Url() }
            }
        };
        _mocker.GetMock<ITvShowEpisodeRepository>()
            .Setup(x => x.GetByTvShowId(_show.Id))
            .Returns(() => _stored.ToAsyncEnumerable());
        _mocker.GetMock<IHboMaxShowEpisodeReader>()
            .Setup(x => x.Read(It.IsAny<Uri>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => new HboMaxShowEpisodes(_listed, []));
    }

    private Uri Url() => new($"https://www.hbomax.com/gb/en/show/{_fixture.CreateGuid()}");

    private HboMaxListedEpisode Listed(string title, int number = 1)
    {
        var listed = new HboMaxListedEpisode(1, number, title, Url());
        _listed.Add(listed);
        return listed;
    }

    private TvShowEpisode Stored(string title, bool linked = false)
    {
        var episode = new TvShowEpisode(title) { TvShowId = _show.Id };
        if (linked)
        {
            episode.Services = new Dictionary<string, ServiceLink>
            {
                [HboMaxEpisodeLinkResolver.ServiceKey] = new() { Url = Url() }
            };
        }

        _stored.Add(episode);
        return episode;
    }

    private HboMaxEpisodeLinkResolver Sut() => _mocker.CreateInstance<HboMaxEpisodeLinkResolver>();

    [Fact(DisplayName =
        "A stored episode with no HBO Max link is matched to the listed episode with its title, ignoring case and punctuation.")]
    public async Task title_match_is_planned()
    {
        // Arrange
        var episode = Stored("the science of joy!");
        var listed = Listed("The Science of Joy");

        // Act
        var plan = await Sut().Plan(_show, CancellationToken.None);

        // Assert
        plan.Matches.Should().ContainSingle().Which.Should()
            .Be(new HboMaxLinkMatch(episode.Id, episode.Title, listed));
    }

    [Fact(DisplayName =
        "A linked episode is left alone, a repeated title is ambiguous, and the rest are reported.")]
    public async Task uncertain_episodes_are_not_matched()
    {
        // Arrange
        Stored("Linked", linked: true);
        Stored("Twice");
        Stored("Gone");
        Listed("Linked");
        Listed("Twice", 2);
        Listed("Twice", 3);
        Listed("Unseen", 4);

        // Act
        var plan = await Sut().Plan(_show, CancellationToken.None);

        // Assert
        plan.Matches.Should().BeEmpty();
        plan.AlreadyLinked.Should().Be(1);
        plan.Ambiguous.Should().Equal("Twice");
        plan.UnmatchedStored.Should().Equal("Gone");
        plan.NotStored.Select(x => x.Title).Should().Equal("Unseen");
    }

    [Fact(DisplayName = "A show with no HBO Max watch link is skipped and no page is read.")]
    public async Task show_without_link_is_skipped()
    {
        // Arrange
        _show.Services = null;

        // Act
        var plan = await Sut().Plan(_show, CancellationToken.None);

        // Assert
        plan.Status.Should().Be(HboMaxLinkPlanStatus.Skipped);
        _mocker.GetMock<IHboMaxShowEpisodeReader>().VerifyNoOtherCalls();
    }

    [Fact(DisplayName = "Planning writes nothing.")]
    public async Task plan_writes_nothing()
    {
        // Arrange
        Stored("Joy");
        Listed("Joy");

        // Act
        await Sut().Plan(_show, CancellationToken.None);

        // Assert
        _mocker.GetMock<ITvShowEpisodeRepository>().Verify(x => x.GetByTvShowId(_show.Id), Times.Once);
        _mocker.GetMock<ITvShowEpisodeRepository>().VerifyNoOtherCalls();
    }

    [Fact(DisplayName = "Applying patches only services, keeping the episode's other links.")]
    public async Task apply_adds_the_link()
    {
        // Arrange
        var episode = Stored("Joy");
        var other = new ServiceLink { Url = _fixture.Create<Uri>() };
        episode.Services = new Dictionary<string, ServiceLink> { ["discoveryPlus"] = other };
        var listed = Listed("Joy");
        var etag = _fixture.Create<string>();
        CataloguePlayableFieldPatch? patch = null;
        _mocker.GetMock<ITvShowEpisodeRepository>()
            .Setup(x => x.GetTvShowEpisodeWithETag(_show.Id, episode.Id))
            .ReturnsAsync(new ETagged<TvShowEpisode>(episode, etag, ServicesDefined: true));
        _mocker.GetMock<ITvShowEpisodeRepository>()
            .Setup(x => x.PatchFields(_show.Id, episode.Id, etag, It.IsAny<CataloguePlayableFieldPatch>()))
            .Callback((Guid _, Guid _, string _, CataloguePlayableFieldPatch sent) => patch = sent)
            .ReturnsAsync(CataloguePlayablePatchOutcome.Patched);
        var sut = Sut();
        var plan = await sut.Plan(_show, CancellationToken.None);

        // Act
        var result = await sut.Apply(plan, CancellationToken.None);

        // Assert
        result.Should().Be(new HboMaxLinkApplyResult(1, 0, 0));
        patch!.SetYouTubeId.Should().BeFalse();
        patch.Services!["discoveryPlus"].Url.Should().Be(other.Url);
        patch.Services[StreamingServiceWire.ToKey(StreamingService.HboMax)].Url.Should().Be(listed.Url);
    }

    [Fact(DisplayName =
        "Nothing is written when a season could not be read in full, since a title may not be the only one.")]
    public async Task apply_refuses_an_incomplete_listing()
    {
        // Arrange
        Stored("Pilot");
        Listed("Pilot");
        _mocker.GetMock<IHboMaxShowEpisodeReader>()
            .Setup(x => x.Read(It.IsAny<Uri>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => new HboMaxShowEpisodes(_listed, [2]));
        var sut = Sut();
        var plan = await sut.Plan(_show, CancellationToken.None);

        // Act
        var result = await sut.Apply(plan, CancellationToken.None);

        // Assert
        result.Linked.Should().Be(0);
        result.Refused.Should().Contain("2");
        _mocker.GetMock<ITvShowEpisodeRepository>().Verify(x => x.GetByTvShowId(_show.Id), Times.Once);
        _mocker.GetMock<ITvShowEpisodeRepository>().VerifyNoOtherCalls();
    }

    [Fact(DisplayName = "An episode that gained a link after planning is not written.")]
    public async Task apply_does_not_replace_a_link()
    {
        // Arrange
        var episode = Stored("Joy");
        Listed("Joy");
        var sut = Sut();
        var plan = await sut.Plan(_show, CancellationToken.None);
        episode.Services = new Dictionary<string, ServiceLink>
        {
            [HboMaxEpisodeLinkResolver.ServiceKey] = new() { Url = Url() }
        };
        _mocker.GetMock<ITvShowEpisodeRepository>()
            .Setup(x => x.GetTvShowEpisodeWithETag(_show.Id, episode.Id))
            .ReturnsAsync(new ETagged<TvShowEpisode>(episode, _fixture.Create<string>()));

        // Act
        var result = await sut.Apply(plan, CancellationToken.None);

        // Assert
        result.Should().Be(new HboMaxLinkApplyResult(0, 1, 0));
        _mocker.GetMock<ITvShowEpisodeRepository>().Verify(
            x => x.PatchFields(
                It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<CataloguePlayableFieldPatch>()),
            Times.Never);
    }
}
