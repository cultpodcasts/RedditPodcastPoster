using Api.Models;
using Api.Services.Discovery;
using FluentAssertions;
using Moq;
using Moq.AutoMock;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.Models.Discovery;
using RedditPodcastPoster.Models.StagedSubmissions;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using Xunit;

namespace FunctionHost.Tests.Api.Services;

public class StagedDiscoveryCardReaderRules
{
    private readonly DomainTestFixture _fixture = new();
    private readonly AutoMocker _mocker = new();

    [Fact(DisplayName =
        "A pending Discovery item returns its card from the Discovery result, with the matching podcast, and an empty image, show name and services are filled without any write (#2333).")]
    public async Task discovery_item_returns_its_card()
    {
        // Arrange
        var podcastId = _fixture.CreateGuid();
        var result = new DiscoveryResult
        {
            Id = _fixture.CreateGuid(),
            ShowName = _fixture.CreateTitle(),
            EpisodeName = _fixture.CreateTitle(),
            ImageUrl = new Uri($"https://{_fixture.CreateYouTubeId()}.example/image"),
            Urls = new DiscoveryResultUrls { Spotify = new Uri($"https://open.spotify.com/episode/{_fixture.CreateYouTubeId()}") },
            Subjects = [_fixture.CreateTitle()],
            AcceptProbability = 0.5f,
            MatchingPodcastIds = [podcastId]
        };
        GivenReport(result);
        var info = new DiscoveryPodcastInfo(_fixture.CreateTitle(), false, 3);
        _mocker.GetMock<IDiscoveryResultsService>()
            .Setup(x => x.GetPodcastInfo(It.IsAny<IEnumerable<DiscoveryResult>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Dictionary<Guid, DiscoveryPodcastInfo> { [podcastId] = info });
        var item = Item(result.Id);
        var sut = _mocker.CreateInstance<StagedDiscoveryCardReader>();

        // Act
        var cards = await sut.Read([item], CancellationToken.None);

        // Assert
        var card = cards[item.Id];
        card.ShowName.Should().Be(result.ShowName);
        card.Subjects.Should().Equal(result.Subjects);
        card.AcceptProbability.Should().Be(0.5f);
        card.MatchingPodcasts.Should().ContainSingle().Which.Should()
            .BeEquivalentTo(new { Id = podcastId, info.Name, Removed = true, VisibleEpisodes = 3 });
        item.Scraped.Image.Should().Be(result.ImageUrl);
        item.Scraped.ShowName.Should().Be(result.ShowName);
        item.Scraped.Services.Should().ContainKey("spotify");
        _mocker.GetMock<IDiscoveryResultsRepository>().Verify(
            x => x.Save(It.IsAny<DiscoveryResultsDocument>()), Times.Never);
    }

    [Fact(DisplayName = "When the Discovery results cannot be read, no card is returned and the read still answers (#2333).")]
    public async Task failed_lookup_returns_no_cards()
    {
        // Arrange
        _mocker.GetMock<IDiscoveryResultsRepository>()
            .Setup(x => x.GetByResultIds(It.IsAny<IReadOnlyCollection<Guid>>()))
            .Throws(new InvalidOperationException(_fixture.CreateTitle()));
        var sut = _mocker.CreateInstance<StagedDiscoveryCardReader>();

        // Act
        var cards = await sut.Read([Item(_fixture.CreateGuid())], CancellationToken.None);

        // Assert
        cards.Should().BeEmpty();
    }

    private void GivenReport(DiscoveryResult result)
    {
        var report = new DiscoveryResultsDocument(DateTime.UtcNow, [result]) { SearchSince = _fixture.CreateTitle() };
        _mocker.GetMock<IDiscoveryResultsRepository>()
            .Setup(x => x.GetByResultIds(It.IsAny<IReadOnlyCollection<Guid>>()))
            .Returns(new[] { report }.ToAsyncEnumerable());
    }

    private StagedSubmission Item(Guid resultId) => new()
    {
        Id = _fixture.CreateGuid(),
        State = StagedSubmissionState.Staged,
        Source = StagedSubmissionSource.Discovery,
        DiscoveryResultId = resultId,
        SubmittedUrl = new Uri($"https://open.spotify.com/episode/{_fixture.CreateYouTubeId()}"),
        NormalisedUrls = [],
        Submitter = new StagedSubmissionSubmitter { Subject = _fixture.CreateTitle(), Permission = "curate" }
    };
}
