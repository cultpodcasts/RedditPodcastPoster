using FluentAssertions;
using Moq;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.Models.Episodes;
using RedditPodcastPoster.Models.News;
using RedditPodcastPoster.Models.Podcasts;
using RedditPodcastPoster.PodcastServices.Abstractions.Models;
using RedditPodcastPoster.PodcastServices.Tests.Support;
using RedditPodcastPoster.PodcastServices.Updaters;
using Xunit;

namespace RedditPodcastPoster.PodcastServices.Tests.BusinessRules.Indexing;

/// <summary>
/// #1615: PodcastUpdater discovers each additional YouTube channel after the main channel and merges those episodes.
/// </summary>
public class PodcastAdditionalYouTubeChannelIndexingRules
{
    private static readonly TimeSpan PostableDuration =
        PodcastUpdaterTestHarness.DefaultPostingCriteria.MinimumDuration + TimeSpan.FromMinutes(5);

    private readonly DomainTestFixture _fixture = new();

    [Fact(DisplayName =
        "Indexer discovers episodes from a podcast's additional YouTube channel after the main channel and saves them under the same podcast, de-duplicated by YouTube id.")]
    public async Task additional_channel_episodes_are_discovered_and_saved()
    {
        // Arrange
        var harness = new PodcastUpdaterTestHarness();
        var mainChannelId = _fixture.CreateYouTubeChannelId();
        var additionalChannelId = _fixture.CreateYouTubeChannelId();
        var podcast = _fixture.CreatePodcast(p =>
        {
            p.YouTubeChannelId = mainChannelId;
            p.YouTubePlaylistId = string.Empty;
            p.SpotifyId = string.Empty;
            p.AppleId = null;
            p.IndexAllEpisodes = true;
            p.BypassShortEpisodeChecking = true;
            p.AdditionalYouTubeChannels = [AdditionalYouTubeChannel.ChannelWide(additionalChannelId)];
        });
        harness.PodcastRepository.Seed(podcast);

        var mainEpisode = _fixture.CreateYouTubeCatalogueEpisode(b =>
            b.WithRelease(DomainTestFixture.UtcDateDaysAgo(1)).WithDuration(PostableDuration));
        var additionalEpisode = _fixture.CreateYouTubeCatalogueEpisode(b =>
            b.WithRelease(DomainTestFixture.UtcDateDaysAgo(1)).WithDuration(PostableDuration));
        var mainYouTubeId = EpisodeServicePresence.YouTubeEpisodeId(mainEpisode)!;
        var additionalYouTubeId = EpisodeServicePresence.YouTubeEpisodeId(additionalEpisode)!;

        var providerCalls = new List<string>();
        harness.EpisodeProvider
            .Setup(x => x.GetEpisodes(It.IsAny<PodcastBase>(), It.IsAny<IEnumerable<Episode>>(), It.IsAny<IndexingContext>()))
            .ReturnsAsync((Podcast source, IEnumerable<Episode> _, IndexingContext __) =>
            {
                providerCalls.Add(source.YouTubeChannelId);
                if (string.Equals(source.YouTubeChannelId, mainChannelId, StringComparison.Ordinal))
                {
                    return [mainEpisode];
                }

                if (string.Equals(source.YouTubeChannelId, additionalChannelId, StringComparison.Ordinal))
                {
                    source.SpotifyId.Should().BeEmpty();
                    return [additionalEpisode];
                }

                return [];
            });

        // Act
        await harness.Updater.Update(
            podcast,
            enrichOnly: false,
            PodcastUpdaterTestHarness.DefaultIndexingContext());

        // Assert
        providerCalls.Should().Equal(mainChannelId, additionalChannelId);
        harness.EpisodeRepository.SavedEpisodes.Select(EpisodeServicePresence.YouTubeEpisodeId)
            .Should().BeEquivalentTo([mainYouTubeId, additionalYouTubeId]);
    }

    [Fact(DisplayName =
        "Indexer: when a podcast discovers a channel-wide additional YouTube channel that a playlist-scoped sibling " +
        "podcast already holds a video on, that video is not saved under the discovering podcast, because sibling " +
        "playlist exclusion applies to additional channels as it does for news parents (#1615 / #1370).")]
    public async Task channel_wide_additional_defers_to_playlist_scoped_sibling()
    {
        // Arrange
        var harness = new PodcastUpdaterTestHarness();
        var mainChannelId = _fixture.CreateYouTubeChannelId();
        var additionalChannelId = _fixture.CreateYouTubeChannelId();
        var siblingPlaylistId = _fixture.CreateYouTubePlaylistId();
        var podcast = _fixture.CreatePodcast(p =>
        {
            p.YouTubeChannelId = mainChannelId;
            p.YouTubePlaylistId = string.Empty;
            p.SpotifyId = string.Empty;
            p.AppleId = null;
            p.IndexAllEpisodes = true;
            p.BypassShortEpisodeChecking = true;
            p.AdditionalYouTubeChannels = [AdditionalYouTubeChannel.ChannelWide(additionalChannelId)];
        });
        var sibling = _fixture.CreatePodcast(p =>
        {
            p.YouTubeChannelId = additionalChannelId;
            p.YouTubePlaylistId = siblingPlaylistId;
        });
        harness.PodcastRepository.Seed(podcast, sibling);

        var heldBySibling = _fixture.CreateYouTubeCatalogueEpisode(b =>
            b.WithRelease(DomainTestFixture.UtcDateDaysAgo(1)).WithDuration(PostableDuration));
        var channelOnly = _fixture.CreateYouTubeCatalogueEpisode(b =>
            b.WithRelease(DomainTestFixture.UtcDateDaysAgo(1)).WithDuration(PostableDuration));
        var heldYouTubeId = EpisodeServicePresence.YouTubeEpisodeId(heldBySibling)!;
        var channelOnlyYouTubeId = EpisodeServicePresence.YouTubeEpisodeId(channelOnly)!;
        await harness.EpisodeRepository.Save([
            _fixture.CreateStoredEpisode(sibling, e =>
            {
                e.ReleaseUtc = DomainTestFixture.UtcDateDaysAgo(1);
                e.Ids = new EpisodeIds { YouTube = heldYouTubeId };
            })
        ]);

        harness.EpisodeProvider
            .Setup(x => x.GetEpisodes(It.IsAny<PodcastBase>(), It.IsAny<IEnumerable<Episode>>(), It.IsAny<IndexingContext>()))
            .ReturnsAsync((Podcast source, IEnumerable<Episode> _, IndexingContext __) =>
            {
                if (string.Equals(source.YouTubeChannelId, mainChannelId, StringComparison.Ordinal))
                {
                    return [];
                }

                if (string.Equals(source.YouTubeChannelId, additionalChannelId, StringComparison.Ordinal))
                {
                    return [heldBySibling, channelOnly];
                }

                return [];
            });

        // Act
        await harness.Updater.Update(
            podcast,
            enrichOnly: false,
            PodcastUpdaterTestHarness.DefaultIndexingContext());

        // Assert
        harness.EpisodeRepository.SavedEpisodes
            .Where(e => e.PodcastId == podcast.Id)
            .Select(EpisodeServicePresence.YouTubeEpisodeId)
            .Should().Equal(channelOnlyYouTubeId);
    }
}
