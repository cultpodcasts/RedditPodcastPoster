using System.Linq.Expressions;
using FluentAssertions;
using Microsoft.Azure.Cosmos;
using Moq;
using Moq.AutoMock;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.Models.Episodes;
using RedditPodcastPoster.Models.News;
using RedditPodcastPoster.Models.Podcasts;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using RedditPodcastPoster.Persistence.Repositories;

namespace RedditPodcastPoster.Persistence.Tests.BusinessRules;

/// <summary>ADR 0008: the read and index paths see both podcast kinds.</summary>
public class AllPodcastRepositoryRules
{
    private readonly DomainTestFixture _fixture = new();
    private readonly AutoMocker _mocker = new();
    private readonly Mock<IPodcastRepository> _podcasts;
    private readonly Mock<INewsPodcastRepository> _newsPodcasts;
    private readonly Podcast _podcast;
    private readonly NewsPodcast _newsPodcast;
    private readonly AllPodcastRepository _sut;

    public AllPodcastRepositoryRules()
    {
        _podcasts = _mocker.GetMock<IPodcastRepository>();
        _newsPodcasts = _mocker.GetMock<INewsPodcastRepository>();
        _podcast = _fixture.CreatePodcast();
        _newsPodcast = new NewsPodcast
        {
            Id = _fixture.CreateGuid(),
            Name = _fixture.CreateTitle(),
            NewsOrganisationId = _fixture.CreateGuid(),
            NewsOrganisationName = _fixture.CreateTitle()
        };
        _podcasts.Setup(x => x.GetPodcast(_podcast.Id)).ReturnsAsync(_podcast);
        _newsPodcasts.Setup(x => x.GetNewsPodcast(_newsPodcast.Id)).ReturnsAsync(_newsPodcast);
        _sut = _mocker.CreateInstance<AllPodcastRepository>();
    }

    [Fact(DisplayName = "An id is found in whichever of the two kinds holds it.")]
    public async Task id_is_found_in_either_kind()
    {
        // Arrange

        // Act
        var podcast = await _sut.GetPodcast(_podcast.Id);
        var newsPodcast = await _sut.GetPodcast(_newsPodcast.Id);
        var missing = await _sut.GetPodcast(_fixture.CreateGuid());

        // Assert
        podcast.Should().BeSameAs(_podcast);
        newsPodcast.Should().BeSameAs(_newsPodcast);
        missing.Should().BeNull();
    }

    [Fact(DisplayName = "An episode with a news organisation has a news podcast parent, and no other kind is read.")]
    public async Task linked_episode_resolves_to_the_news_podcast()
    {
        // Arrange
        var episode = _fixture.CreateStoredEpisode(_podcast, e =>
        {
            e.PodcastId = _newsPodcast.Id;
            e.NewsOrganisationId = _newsPodcast.NewsOrganisationId;
            e.NewsOrganisationName = _newsPodcast.NewsOrganisationName;
        });

        // Act
        var parent = await _sut.GetParent(episode);

        // Assert
        parent.Should().BeSameAs(_newsPodcast);
        _podcasts.Verify(x => x.GetPodcast(It.IsAny<Guid>()), Times.Never);
    }

    [Fact(DisplayName =
        "An episode with no news organisation under a news podcast id still resolves, because a transfer sets the " +
        "episode members after it moves the parent.")]
    public async Task unlinked_episode_of_a_moved_parent_resolves_by_id()
    {
        // Arrange
        var episode = _fixture.CreateStoredEpisode(_podcast, e => e.PodcastId = _newsPodcast.Id);

        // Act
        var parent = await _sut.GetParent(episode);

        // Assert
        parent.Should().BeSameAs(_newsPodcast);
    }

    [Fact(DisplayName = "Saving a parent writes to the container of its own kind only.")]
    public async Task save_goes_to_the_kind_of_the_parent()
    {
        // Arrange

        // Act
        await _sut.Save(_newsPodcast);

        // Assert
        _newsPodcasts.Verify(x => x.Save(_newsPodcast), Times.Once);
        _podcasts.Verify(x => x.Save(It.IsAny<Podcast>()), Times.Never);
    }

    [Fact(DisplayName =
        "A list of all kinds holds an id once, even when both containers return it during a transfer.")]
    public async Task all_lists_an_id_once()
    {
        // Arrange
        var copy = new NewsPodcast { Id = _podcast.Id };
        _podcasts.Setup(x => x.GetAll()).Returns(new[] { _podcast }.ToAsyncEnumerable());
        _newsPodcasts.Setup(x => x.GetAll()).Returns(new[] { copy, _newsPodcast }.ToAsyncEnumerable());

        // Act
        var all = await _sut.GetAll().ToListAsync();

        // Assert
        all.Should().Equal(_podcast, _newsPodcast);
    }

    [Fact(DisplayName = "A query over all kinds puts the same condition to each kind.")]
    public async Task query_condition_is_applied_to_each_kind()
    {
        // Arrange
        var name = _newsPodcast.Name;
        _podcasts.Setup(x => x.GetAllBy(It.IsAny<Expression<Func<Podcast, bool>>>()))
            .Returns((Expression<Func<Podcast, bool>> selector) =>
                new[] { _podcast }.Where(selector.Compile()).ToAsyncEnumerable());
        _newsPodcasts.Setup(x => x.GetAllBy(It.IsAny<Expression<Func<NewsPodcast, bool>>>()))
            .Returns((Expression<Func<NewsPodcast, bool>> selector) =>
                new[] { _newsPodcast }.Where(selector.Compile()).ToAsyncEnumerable());

        // Act
        var found = await _sut.GetAllBy(x => x.Name == name).ToListAsync();

        // Assert
        found.Should().Equal(_newsPodcast);
    }

    [Fact(DisplayName =
        "Saving an episode later than a news podcast's latest release moves that news podcast's latest release on.")]
    public async Task episode_save_updates_the_news_podcast_latest_release()
    {
        // Arrange
        _newsPodcast.LatestReleased = DateTime.UtcNow.AddDays(-2);
        var episode = _fixture.CreateStoredEpisode(_podcast, e =>
        {
            e.PodcastId = _newsPodcast.Id;
            e.NewsOrganisationId = _newsPodcast.NewsOrganisationId;
            e.NewsOrganisationName = _newsPodcast.NewsOrganisationName;
            e.ReleaseUtc = DateTime.UtcNow.AddDays(-1);
        });
        var parents = _mocker.GetMock<IAllPodcastRepository>();
        parents.Setup(x => x.GetParent(episode)).ReturnsAsync(_newsPodcast);
        var episodes = _mocker.CreateInstance<EpisodeRepository>();

        // Act
        await episodes.Save(episode);

        // Assert
        _newsPodcast.LatestReleased.Should().Be(episode.ReleaseUtc);
        parents.Verify(x => x.Save(_newsPodcast), Times.Once);
        _mocker.GetMock<Container>().Invocations.Should().NotBeEmpty();
    }

    [Fact(DisplayName = "An episode taking a news podcast's properties takes its organisation too.")]
    public void news_podcast_properties_set_the_organisation()
    {
        // Arrange
        var episode = _fixture.CreateStoredEpisode(_podcast);

        // Act
        var (updated, _) = episode.SetPodcastProperties(_newsPodcast);

        // Assert
        updated.Should().BeTrue();
        episode.PodcastId.Should().Be(_newsPodcast.Id);
        episode.NewsOrganisationId.Should().Be(_newsPodcast.NewsOrganisationId);
        episode.NewsOrganisationName.Should().Be(_newsPodcast.NewsOrganisationName);
    }

    [Fact(DisplayName =
        "An episode taking a podcast's properties loses its news organisation, so a move cannot leave it resolving " +
        "against the wrong kind.")]
    public void podcast_properties_clear_the_organisation()
    {
        // Arrange
        var episode = _fixture.CreateStoredEpisode(_podcast);
        episode.SetPodcastProperties(_newsPodcast);

        // Act
        var (updated, _) = episode.SetPodcastProperties(_podcast);

        // Assert
        updated.Should().BeTrue();
        episode.NewsOrganisationId.Should().BeNull();
        episode.NewsOrganisationName.Should().BeNull();
    }
}
