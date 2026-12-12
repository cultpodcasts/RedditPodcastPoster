using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Moq.AutoMock;
using RedditPodcastPoster.EntitySearchIndexer.D1Search;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.Models.TvShows;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using Xunit;

namespace Indexer.Tests.BusinessRules;

/// <summary>#1414: a TV show's episodes are re-pushed to D1 when the show's news-organisation facet changes.</summary>
public class D1SearchTvShowRepushRules
{
    private readonly DomainTestFixture _fixture = new();
    private readonly AutoMocker _mocker = new();
    private List<D1SearchDocument> _sent = [];

    public D1SearchTvShowRepushRules()
    {
        _mocker.Use(NullLogger<D1SearchTvShowRepush>.Instance);
        _mocker.GetMock<ID1SearchSyncClient>()
            .Setup(c => c.UpsertDocuments(It.IsAny<IReadOnlyCollection<D1SearchDocument>>(), It.IsAny<CancellationToken>()))
            .Callback((IReadOnlyCollection<D1SearchDocument> docs, CancellationToken _) => _sent = docs.ToList())
            .ReturnsAsync(D1SearchSyncResult.Empty);
    }

    private TvShow Show(Guid? organisationId) =>
        new(_fixture.CreateTitle()) { Id = _fixture.CreateGuid(), NewsOrganisationId = organisationId };

    private TvShowEpisode Episode(TvShow show, bool removed = false) =>
        new(_fixture.CreateTitle()) { Id = _fixture.CreateGuid(), TvShowId = show.Id, Removed = removed };

    private void Episodes(TvShow show, params TvShowEpisode[] episodes) =>
        _mocker.GetMock<ITvShowEpisodeRepository>()
            .Setup(r => r.GetByTvShowId(show.Id))
            .Returns(() => episodes.ToAsyncEnumerable());

    [Fact(DisplayName =
        "Setting a TV show's news organisation re-pushes each eligible episode with that organisation and skips a " +
        "removed episode, because no episode _ts changes and the drip would never send them.")]
    public async Task repush_sends_eligible_episodes_with_the_organisation()
    {
        // Arrange
        var organisationId = _fixture.CreateGuid();
        var show = Show(organisationId);
        var first = Episode(show);
        var second = Episode(show);
        Episodes(show, first, second, Episode(show, removed: true));
        var sut = _mocker.CreateInstance<D1SearchTvShowRepush>();

        // Act
        var result = await sut.Repush(show, CancellationToken.None);

        // Assert
        result.Succeeded.Should().BeTrue();
        result.Episodes.Should().Be(2);
        _sent.Select(d => d.Id).Should().BeEquivalentTo([first.Id.ToString(), second.Id.ToString()]);
        _sent.Should().OnlyContain(d => d.NewsOrganisationId == organisationId.ToString());
    }

    [Fact(DisplayName =
        "Clearing a TV show's news organisation re-pushes its episodes with no newsOrganisationId, which clears the " +
        "facet in D1.")]
    public async Task repush_after_clearing_sends_no_organisation()
    {
        // Arrange
        var show = Show(null);
        Episodes(show, Episode(show));
        var sut = _mocker.CreateInstance<D1SearchTvShowRepush>();

        // Act
        await sut.Repush(show, CancellationToken.None);

        // Assert
        _sent.Should().ContainSingle().Which.NewsOrganisationId.Should().BeNull();
    }

    [Fact(DisplayName =
        "When D1 does not confirm the re-push the result reports the failed documents instead of throwing, because the " +
        "sync client has already queued them for the retry job.")]
    public async Task unconfirmed_push_is_reported_not_thrown()
    {
        // Arrange
        var show = Show(_fixture.CreateGuid());
        var episode = Episode(show);
        Episodes(show, episode);
        _mocker.GetMock<ID1SearchSyncClient>()
            .Setup(c => c.UpsertDocuments(It.IsAny<IReadOnlyCollection<D1SearchDocument>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new D1SearchSyncResult(0, 0,
                [new D1SearchSyncFailure(episode.Id.ToString(), D1SearchSyncOperation.Upsert, 1, "boom", DateTime.UtcNow)]));
        var sut = _mocker.CreateInstance<D1SearchTvShowRepush>();

        // Act
        var result = await sut.Repush(show, CancellationToken.None);

        // Assert
        result.Succeeded.Should().BeFalse();
        result.Failed.Should().Be(1);
    }

    [Fact(DisplayName =
        "A Cosmos failure reading the show's episodes is returned as ReadFailed and never thrown, so the curator's " +
        "saved change is not lost.")]
    public async Task read_failure_is_reported_not_thrown()
    {
        // Arrange
        var show = Show(_fixture.CreateGuid());
        _mocker.GetMock<ITvShowEpisodeRepository>()
            .Setup(r => r.GetByTvShowId(show.Id))
            .Throws(new InvalidOperationException("cosmos down"));
        var sut = _mocker.CreateInstance<D1SearchTvShowRepush>();

        // Act
        var result = await sut.Repush(show, CancellationToken.None);

        // Assert
        result.ReadFailed.Should().BeTrue();
        _mocker.GetMock<ID1SearchSyncClient>().Verify(
            c => c.UpsertDocuments(It.IsAny<IReadOnlyCollection<D1SearchDocument>>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }
}
