using FluentAssertions;
using Microsoft.Azure.Cosmos;
using Moq.AutoMock;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.Models.Episodes;
using RedditPodcastPoster.Persistence.Repositories;

namespace RedditPodcastPoster.Persistence.Tests.BusinessRules;

public class EpisodeRepositoryNewsOrganisationLinkRules
{
    private readonly DomainTestFixture _fixture = new();
    private readonly AutoMocker _mocker = new();
    private readonly Episode _episode;

    public EpisodeRepositoryNewsOrganisationLinkRules()
    {
        _episode = _fixture.CreateStoredEpisode(
            _fixture.CreatePodcast(), e => e.NewsOrganisationName = _fixture.CreateTitle());
    }

    [Fact(DisplayName =
        "Save, Restore and TryReplace refuse an episode with half a news organisation link and never touch the " +
        "container, because a half link must not be stored (ADR 0008).")]
    public async Task half_a_link_is_never_written()
    {
        // Arrange
        var etag = _fixture.CreateShortTitle();
        var sut = _mocker.CreateInstance<EpisodeRepository>();

        // Act
        var save = () => sut.Save(_episode);
        var restore = () => sut.Restore(_episode);
        var replace = () => sut.TryReplace(_episode, etag);

        // Assert
        await save.Should().ThrowAsync<InvalidOperationException>();
        await restore.Should().ThrowAsync<InvalidOperationException>();
        await replace.Should().ThrowAsync<InvalidOperationException>();
        _mocker.GetMock<Container>().Invocations.Should().BeEmpty();
    }
}
