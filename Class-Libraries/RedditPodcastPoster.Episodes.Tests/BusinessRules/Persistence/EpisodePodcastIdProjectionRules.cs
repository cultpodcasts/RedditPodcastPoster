using FluentAssertions;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.Models.Episodes;
using Xunit;

namespace RedditPodcastPoster.Episodes.Tests.BusinessRules.Persistence;

public class EpisodePodcastIdProjectionRules
{
    private readonly DomainTestFixture _fixture = new();

    [Fact(DisplayName =
        "SetPodcastProperties projects the parent podcast's Spotify and main YouTube channel ids onto the episode, because " +
        "the D1 episode document must follow a podcast id change without a manual reconcile (#1706).")]
    public void set_podcast_properties_projects_podcast_spotify_and_youtube_channel_ids()
    {
        // Arrange
        var podcast = _fixture.CreatePodcast(p =>
        {
            p.SpotifyId = "4mhwtKjyV3b5JgS2Ck7yqB";
            p.YouTubeChannelId = "UCabcdefghijklmnopqrstuv";
        });
        var episode = _fixture.BuildEpisode().WithPodcast(podcast).Create();

        // Act
        var (updated, _) = episode.SetPodcastProperties(podcast);

        // Assert
        updated.Should().BeTrue();
        episode.PublisherSpotifyId.Should().Be("4mhwtKjyV3b5JgS2Ck7yqB");
        episode.PublisherYouTubeChannelId.Should().Be("UCabcdefghijklmnopqrstuv");
    }

    [Fact(DisplayName =
        "SetPodcastProperties clears the projected podcast ids when the podcast's ids are blank, because a removed id " +
        "must not stay on the episode document (#1706).")]
    public void set_podcast_properties_clears_blank_podcast_ids()
    {
        // Arrange
        var podcast = _fixture.CreatePodcast(p =>
        {
            p.SpotifyId = " ";
            p.YouTubeChannelId = string.Empty;
        });
        var episode = _fixture.BuildEpisode()
            .WithPodcast(podcast)
            .Customize(e =>
            {
                e.PublisherSpotifyId = "4mhwtKjyV3b5JgS2Ck7yqB";
                e.PublisherYouTubeChannelId = "UCabcdefghijklmnopqrstuv";
            })
            .Create();

        // Act
        var (updated, _) = episode.SetPodcastProperties(podcast);

        // Assert
        updated.Should().BeTrue();
        episode.PublisherSpotifyId.Should().BeNull();
        episode.PublisherYouTubeChannelId.Should().BeNull();
    }
}
