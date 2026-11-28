using Api.Models;
using Api.Services.Podcasts;
using Api.Services.YouTube;
using Azure.Search.Documents;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Moq;
using Moq.AutoMock;
using RedditPodcastPoster.Cloudflare.Models;
using RedditPodcastPoster.EntitySearchIndexer.Models;
using RedditPodcastPoster.EntitySearchIndexer.Services;
using RedditPodcastPoster.Episodes.TestSupport.Fakes;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.Models.Episodes;
using RedditPodcastPoster.Persistence.Abstractions.FileKeys;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using RedditPodcastPoster.Persistence.FileKeys;
using RedditPodcastPoster.PodcastServices.YouTube.Playlist;
using RedditPodcastPoster.UrlShortening.Services;
using Xunit;

namespace FunctionHost.Tests.Api.Services.Podcasts;

/// <summary>#1606: podcast PATCH flip/clear unlisted hydrates ParentUnlisted and deletes search docs on flip.</summary>
public class PodcastUpdateServiceUnlistedRules
{
    private readonly DomainTestFixture _fixture = new();
    private readonly AutoMocker _mocker = new();
    private readonly InMemoryPodcastRepository _podcasts = new();
    private readonly InMemoryEpisodeRepository _episodes = new();

    public PodcastUpdateServiceUnlistedRules()
    {
        _mocker.Use<IPodcastRepository>(_podcasts);
        _mocker.Use<IEpisodeRepository>(_episodes);
        _mocker.Use(CreateUninitializedSearchClient());
        _mocker.GetMock<ILogger<PodcastChangeApplier>>();
        _mocker.GetMock<ILogger<PodcastUpdateService>>();
        _mocker.Use<IFileKeyClaimStore>(new InMemoryFileKeyClaimStore());
        _mocker.Use<IFileKeyAllocator>(_mocker.CreateInstance<FileKeyAllocator>());
        _mocker.Use(_mocker.CreateInstance<PodcastEpisodeProjectionHelper>());
        _mocker.GetMock<IYouTubePlaylistGuard>()
            .Setup(g => g.Check(It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((YouTubePlaylistValidation?)null);
        _mocker.GetMock<IYouTubePlaylistGuard>()
            .Setup(g => g.CheckChannelAgainstPlaylist(
                It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<string?>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync((YouTubePlaylistValidation?)null);
        _mocker.GetMock<IShortnerService>()
            .Setup(s => s.Delete(It.IsAny<IEnumerable<PodcastEpisode>>()))
            .ReturnsAsync(new DeleteResult(true));
        _mocker.GetMock<IEpisodeSearchIndexerService>()
            .Setup(s => s.IndexEpisodes(It.IsAny<IEnumerable<Guid>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new EntitySearchIndexerResponse());
    }

    [Fact(DisplayName =
        "Plain English rule: when a podcast PATCH sets unlisted true, then ParentUnlisted is hydrated on episodes and search docs are deleted, " +
        "because unlisted series must leave public search immediately while staying in Cosmos (#1606).")]
    public async Task flip_to_unlisted_hydrates_parent_unlisted_and_deletes_search_docs()
    {
        // Arrange
        var podcast = SeedListedPodcast();
        var episode = SeedEpisode(podcast);

        // Act
        var result = await Update(podcast.Id, new PodcastChangeRequest { Unlisted = true });

        // Assert
        result.Status.Should().Be(PodcastUpdateStatus.Accepted);
        _podcasts.GetStored(podcast.Id).IsUnlisted().Should().BeTrue();
        _episodes.GetStored(episode.Id).ParentUnlisted.Should().BeTrue();
        // Uninitialized SearchClient makes DeleteDocumentsAsync fail; FailureDeletingFromIndex proves the delete path ran.
        result.FailureDeletingFromIndex.Should().BeTrue();
        _mocker.GetMock<IShortnerService>()
            .Verify(s => s.Delete(It.IsAny<IEnumerable<PodcastEpisode>>()), Times.Never);
        _mocker.GetMock<IEpisodeSearchIndexerService>()
            .Verify(s => s.IndexEpisodes(It.IsAny<IEnumerable<Guid>>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact(DisplayName =
        "Plain English rule: when a podcast PATCH clears unlisted to false, then ParentUnlisted is cleared on episodes and IndexEpisodes is not called, " +
        "because re-listing relies on Azure Search pull/_ts the same way un-remove does (#1606).")]
    public async Task clear_unlisted_hydrates_without_index_episodes()
    {
        // Arrange
        var podcast = SeedUnlistedPodcast();
        var episode = SeedEpisode(podcast, parentUnlisted: true);

        // Act
        var result = await Update(podcast.Id, new PodcastChangeRequest { Unlisted = false });

        // Assert
        result.Status.Should().Be(PodcastUpdateStatus.Accepted);
        _podcasts.GetStored(podcast.Id).Unlisted.Should().BeNull();
        _episodes.GetStored(episode.Id).ParentUnlisted.Should().BeNull();
        result.FailureDeletingFromIndex.Should().BeFalse();
        _mocker.GetMock<IEpisodeSearchIndexerService>()
            .Verify(s => s.IndexEpisodes(It.IsAny<IEnumerable<Guid>>(), It.IsAny<CancellationToken>()), Times.Never);
        _mocker.GetMock<IShortnerService>()
            .Verify(s => s.Delete(It.IsAny<IEnumerable<PodcastEpisode>>()), Times.Never);
    }

    private RedditPodcastPoster.Models.Podcasts.Podcast SeedListedPodcast()
    {
        var podcast = _fixture.CreatePodcast(p => p.Unlisted = null);
        _podcasts.Seed(podcast);
        return podcast;
    }

    private RedditPodcastPoster.Models.Podcasts.Podcast SeedUnlistedPodcast()
    {
        var podcast = _fixture.CreatePodcast(p => p.Unlisted = true);
        _podcasts.Seed(podcast);
        return podcast;
    }

    private Episode SeedEpisode(RedditPodcastPoster.Models.Podcasts.Podcast podcast, bool parentUnlisted = false)
    {
        var episode = _fixture.CreateStoredEpisode(podcast, e =>
        {
            e.ParentUnlisted = parentUnlisted ? true : null;
        });
        _episodes.Seed(episode);
        return episode;
    }

    private Task<PodcastUpdateResult> Update(Guid podcastId, PodcastChangeRequest request) =>
        _mocker.CreateInstance<PodcastUpdateService>().UpdateAsync(
            new PodcastChangeRequestWrapper(podcastId, request),
            CancellationToken.None);

#pragma warning disable SYSLIB0050
    private static SearchClient CreateUninitializedSearchClient() =>
        (SearchClient)System.Runtime.Serialization.FormatterServices.GetUninitializedObject(typeof(SearchClient));
#pragma warning restore SYSLIB0050
}
