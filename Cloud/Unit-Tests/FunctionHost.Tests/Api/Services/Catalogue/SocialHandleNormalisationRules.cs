using Api.Models;
using Api.Services.Catalogue;
using Api.Services.Podcasts;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.Models.Catalogue;
using RedditPodcastPoster.Models.Films;
using RedditPodcastPoster.Models.News;
using RedditPodcastPoster.Models.Social;
using RedditPodcastPoster.Models.TvShows;
using Xunit;

namespace FunctionHost.Tests.Api.Services.Catalogue;

/// <summary>#1897: every series entity stores a Twitter / Bluesky handle with its leading @, whichever way it was typed.</summary>
public class SocialHandleNormalisationRules
{
    private readonly DomainTestFixture _fixture = new();

    [Fact(DisplayName = "News organisation PATCH normalises twitterHandle and blueskyHandle")]
    public void news_organisation_patch_normalises()
    {
        // Arrange
        var publisher = new NewsOrganisation(_fixture.CreateTitle());

        // Act + Assert
        AssertPublisherNormalises(publisher);
    }

    [Fact(DisplayName = "TV show PATCH normalises twitterHandle and blueskyHandle")]
    public void tv_show_patch_normalises()
    {
        // Arrange
        var publisher = new TvShow(_fixture.CreateTitle());

        // Act + Assert
        AssertPublisherNormalises(publisher);
    }

    [Fact(DisplayName = "News show PATCH normalises twitterHandle and blueskyHandle")]
    public void news_show_patch_normalises()
    {
        // Arrange
        var publisher = new NewsShow(_fixture.CreateTitle());

        // Act + Assert
        AssertPublisherNormalises(publisher);
    }

    [Fact(DisplayName = "Film PATCH normalises twitterHandle and blueskyHandle")]
    public void film_patch_normalises()
    {
        // Arrange
        var publisher = new Film(_fixture.CreateTitle());

        // Act + Assert
        AssertPublisherNormalises(publisher);
    }

    [Fact(DisplayName = "Podcast PATCH normalises twitterHandle and blueskyHandle")]
    public void podcast_patch_normalises()
    {
        // Arrange
        var podcast = _fixture.CreatePodcast();
        var applier = new PodcastChangeApplier(NullLogger<PodcastChangeApplier>.Instance);

        // Act
        applier.Apply(podcast, new PodcastChangeRequest
        {
            TwitterHandle = " sheffieldstar https://x.com/other ",
            BlueskyHandle = "thestar.bsky.social name.example.com"
        });

        // Assert
        podcast.TwitterHandle.Should().Be("@sheffieldstar @other");
        podcast.BlueskyHandle.Should().Be("@thestar.bsky.social @name.example.com");
    }

    [Fact(DisplayName = "A handle already saved with its @ is unchanged by a PATCH, and a Bluesky domain keeps its domain")]
    public void already_prefixed_handles_are_unchanged()
    {
        // Arrange
        var show = new TvShow(_fixture.CreateTitle());

        // Act
        PublisherChangeApplier.Apply(show, new TvShowChangeRequest
        {
            TwitterHandle = "@sheffieldstar",
            BlueskyHandle = "@name.example.com"
        });

        // Assert
        show.TwitterHandle.Should().Be("@sheffieldstar");
        show.BlueskyHandle.Should().Be("@name.example.com");
    }

    [Fact(DisplayName = "A PATCH that clears a handle with an empty or lone @ value clears it")]
    public void empty_or_lone_at_clears_the_handles()
    {
        // Arrange
        var show = new TvShow(_fixture.CreateTitle()) { TwitterHandle = "@old", BlueskyHandle = "@old.example.com" };

        // Act
        PublisherChangeApplier.Apply(show, new TvShowChangeRequest { TwitterHandle = "@", BlueskyHandle = "  " });

        // Assert
        show.TwitterHandle.Should().BeEmpty();
        show.BlueskyHandle.Should().BeNull();
    }

    [Fact(DisplayName = "A PATCH that omits the handles leaves them unchanged")]
    public void omitted_handles_are_unchanged()
    {
        // Arrange
        var show = new TvShow(_fixture.CreateTitle()) { TwitterHandle = "@old", BlueskyHandle = "@old.example.com" };

        // Act
        PublisherChangeApplier.Apply(show, new TvShowChangeRequest());

        // Assert
        show.TwitterHandle.Should().Be("@old");
        show.BlueskyHandle.Should().Be("@old.example.com");
    }

    [Fact(DisplayName = "A PATCH whose Twitter handle has invalid characters is refused with a message naming the handle")]
    public void invalid_twitter_handle_is_refused()
    {
        // Arrange

        // Act
        var error = SocialHandle.ValidateHandles("not-valid!", null);

        // Assert
        error.Should().Contain("not-valid!");
        SocialHandle.ValidateHandles("sheffieldstar", "thestar.example.com").Should().BeNull();
    }

    private static void AssertPublisherNormalises(Publisher publisher)
    {
        PublisherChangeApplier.Apply(publisher, new TvShowChangeRequest
        {
            TwitterHandle = "sheffieldstar",
            BlueskyHandle = "thestar.bsky.social"
        });

        publisher.TwitterHandle.Should().Be("@sheffieldstar");
        publisher.BlueskyHandle.Should().Be("@thestar.bsky.social");
    }
}
