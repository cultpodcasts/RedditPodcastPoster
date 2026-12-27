using System.Linq.Expressions;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Moq;
using Moq.AutoMock;
using Api.Models;
using Api.Services.Podcasts;
using Azure.Search.Documents;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.Models.Episodes;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using RedditPodcastPoster.UrlShortening.Services;
using Xunit;
using Podcast = RedditPodcastPoster.Models.Podcasts.Podcast;

namespace FunctionHost.Tests.Api.Services.Podcasts;

public class PodcastUpdateServiceEpisodeMatchRegexTests
{
    private const string OriginalEpisodeMatchRegex = @"^old(?'episodematch'\d+)$";

    private readonly DomainTestFixture _fixture = new();
    private readonly AutoMocker _mocker = new();
    private readonly Podcast _podcast;

    public PodcastUpdateServiceEpisodeMatchRegexTests()
    {
        _podcast = _fixture.CreatePodcast(p => p.EpisodeMatchRegex = OriginalEpisodeMatchRegex);
        _mocker.Use(CreateUninitializedSearchClient());
        _mocker.GetMock<IPodcastRepository>()
            .Setup(r => r.GetBy(It.IsAny<Expression<Func<Podcast, bool>>>()))
            .ReturnsAsync(() => _podcast);
        _mocker.GetMock<IPodcastRepository>()
            .Setup(r => r.Save(It.IsAny<Podcast>()))
            .Returns(Task.CompletedTask);
        _mocker.GetMock<IEpisodeRepository>()
            .Setup(r => r.GetByPodcastId(It.IsAny<Guid>()))
            .Returns(() => AsyncEnumerable.Empty<Episode>());
        _mocker.GetMock<IShortnerService>();
        _mocker.GetMock<ILogger<PodcastChangeApplier>>();
        _mocker.GetMock<ILogger<PodcastUpdateService>>();
    }

    [Fact(DisplayName =
        "A valid episode-match regex with an episodematch group is accepted and stored verbatim.")]
    public async Task valid_episode_match_regex_is_accepted()
    {
        // Arrange
        const string pattern = @"(?i)\b(?:ep|episode)\s*#?\s*(?'episodematch'\d+)";
        var service = _mocker.CreateInstance<PodcastUpdateService>();

        // Act
        var result = await service.UpdateAsync(
            new PodcastChangeRequestWrapper(_podcast.Id, new PodcastChangeRequest { EpisodeMatchRegex = pattern }),
            CancellationToken.None);

        // Assert
        result.Status.Should().Be(PodcastUpdateStatus.Accepted);
        _podcast.EpisodeMatchRegex.Should().Be(pattern);
        _mocker.GetMock<IPodcastRepository>().Verify(r => r.Save(_podcast), Times.Once);
    }

    [Fact(DisplayName = "A blank episode-match regex is accepted and clears the podcast's episode-match regex.")]
    public async Task blank_episode_match_regex_clears_it()
    {
        // Arrange
        var service = _mocker.CreateInstance<PodcastUpdateService>();

        // Act
        var result = await service.UpdateAsync(
            new PodcastChangeRequestWrapper(_podcast.Id, new PodcastChangeRequest { EpisodeMatchRegex = string.Empty }),
            CancellationToken.None);

        // Assert
        result.Status.Should().Be(PodcastUpdateStatus.Accepted);
        _podcast.EpisodeMatchRegex.Should().BeEmpty();
    }

    [Theory(DisplayName =
        "An episode-match regex that does not compile, or has neither an episodematch nor a title group, is rejected " +
        "with BadRequest and nothing is saved.")]
    [InlineData(@"\bep\s*(?'episodematch'\d+")]
    [InlineData(@"(?i)\bep\s*\d+")]
    public async Task invalid_episode_match_regex_is_rejected(string pattern)
    {
        // Arrange
        var service = _mocker.CreateInstance<PodcastUpdateService>();

        // Act
        var result = await service.UpdateAsync(
            new PodcastChangeRequestWrapper(_podcast.Id, new PodcastChangeRequest { EpisodeMatchRegex = pattern }),
            CancellationToken.None);

        // Assert
        result.Status.Should().Be(PodcastUpdateStatus.BadRequest);
        result.Error.Should().StartWith("Invalid episode-match-regex");
        _podcast.EpisodeMatchRegex.Should().Be(OriginalEpisodeMatchRegex);
        _mocker.GetMock<IPodcastRepository>().Verify(r => r.Save(It.IsAny<Podcast>()), Times.Never);
    }
#pragma warning disable SYSLIB0050
    private static SearchClient CreateUninitializedSearchClient() =>
        (SearchClient)System.Runtime.Serialization.FormatterServices.GetUninitializedObject(typeof(SearchClient));
#pragma warning restore SYSLIB0050
}
