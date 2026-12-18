using System.Text.Json;
using FluentAssertions;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.Models.Catalogue;
using RedditPodcastPoster.Models.Episodes;
using RedditPodcastPoster.Models.Films;
using RedditPodcastPoster.Models.TvShows;
using Xunit;

namespace FunctionHost.Tests.BusinessRules.CarriedPostState;

/// <summary>
/// #1898: moving or attaching an episode must not delete its social-post state; the state goes with it.
/// </summary>
public class CarriedPostStateRules
{
    private readonly DomainTestFixture _fixture = new();

    private Episode NewEpisode() => _fixture.CreateStoredEpisodeWithYouTubeOnly(_fixture.CreatePodcast());

    [Fact(DisplayName =
        "Carrying a posted, tweeted and Bluesky-posted episode onto an unposted target gives the target the posted flag, the tweet id and the Bluesky post, so the item is not posted again.")]
    public void carry_gives_an_unposted_target_the_source_state()
    {
        // Arrange
        var source = NewEpisode();
        source.Posted = true;
        source.TweetPost = _fixture.CreateTitle();
        source.BlueskyPost = _fixture.CreateTitle();
        var target = NewEpisode();

        // Act
        var changed = PostStateCarry.Carry(source, target);

        // Assert
        changed.Should().BeTrue();
        target.Posted.Should().BeTrue();
        target.TweetPost.Should().Be(source.TweetPost);
        target.BlueskyPost.Should().Be(source.BlueskyPost);
        target.Tweeted.Should().BeTrue();
        target.BlueskyPosted.Should().BeTrue();
    }

    [Fact(DisplayName =
        "Carrying legacy tweeted and bluesky flags and a tweet skip reason sets the same flags on the target, because the posters treat every one of them as done.")]
    public void carry_keeps_the_legacy_flags_and_the_skip_reason()
    {
        // Arrange
        var source = NewEpisode();
        source.OldTweeted = true;
        source.OldBlueskyPosted = true;
        source.TweetSkipReason = _fixture.CreateTitle();
        var target = NewEpisode();

        // Act
        PostStateCarry.Carry(source, target);

        // Assert
        target.OldTweeted.Should().BeTrue();
        target.OldBlueskyPosted.Should().BeTrue();
        target.TweetSkipReason.Should().Be(source.TweetSkipReason);
        target.Tweeted.Should().BeTrue();
        target.BlueskyPosted.Should().BeTrue();
    }

    [Fact(DisplayName =
        "A target's own tweet id and Bluesky post are never overwritten by the source's, because the target's post is the one a later un-tweet must find.")]
    public void carry_never_overwrites_the_targets_own_post_ids()
    {
        // Arrange
        var source = NewEpisode();
        source.TweetPost = _fixture.CreateTitle();
        source.BlueskyPost = _fixture.CreateTitle();
        var target = NewEpisode();
        target.TweetPost = _fixture.CreateTitle();
        target.BlueskyPost = _fixture.CreateTitle();
        var ownTweet = target.TweetPost;
        var ownBluesky = target.BlueskyPost;

        // Act
        var changed = PostStateCarry.Carry(source, target);

        // Assert
        changed.Should().BeFalse();
        target.TweetPost.Should().Be(ownTweet);
        target.BlueskyPost.Should().Be(ownBluesky);
    }

    [Fact(DisplayName =
        "Carrying an unposted source onto a target that is posted never lowers the target's state, because a flag is only ever raised.")]
    public void carry_never_downgrades_a_posted_target()
    {
        // Arrange
        var source = NewEpisode();
        var target = NewEpisode();
        target.Posted = true;
        target.TweetPost = _fixture.CreateTitle();
        target.OldBlueskyPosted = true;

        // Act
        var changed = PostStateCarry.Carry(source, target);

        // Assert
        changed.Should().BeFalse();
        target.Posted.Should().BeTrue();
        target.Tweeted.Should().BeTrue();
        target.BlueskyPosted.Should().BeTrue();
    }

    [Fact(DisplayName =
        "Carrying an episode that was never posted changes nothing and reports no change, because an unposted source carries nothing and the target stays postable.")]
    public void carry_of_an_unposted_source_carries_nothing()
    {
        // Arrange
        var source = NewEpisode();
        var target = NewEpisode();

        // Act
        var changed = PostStateCarry.Carry(source, target);

        // Assert
        changed.Should().BeFalse();
        target.Posted.Should().BeFalse();
        target.Tweeted.Should().BeFalse();
        target.BlueskyPosted.Should().BeFalse();
    }

    [Fact(DisplayName =
        "A target tweeted by a legacy flag with no id takes the source's tweet id, because the id is what lets a later un-tweet delete the post.")]
    public void carry_fills_a_missing_tweet_id_on_a_legacy_tweeted_target()
    {
        // Arrange
        var source = NewEpisode();
        source.TweetPost = _fixture.CreateTitle();
        var target = NewEpisode();
        target.OldTweeted = true;

        // Act
        PostStateCarry.Carry(source, target);

        // Assert
        target.TweetPost.Should().Be(source.TweetPost);
    }

    [Fact(DisplayName =
        "A film takes the state of an episode through the same rule as a podcast episode, because a film is IPromotable like every other catalogue playable.")]
    public void carry_onto_a_film_uses_the_same_rule()
    {
        // Arrange
        var source = NewEpisode();
        source.TweetPost = _fixture.CreateTitle();
        source.BlueskyPost = _fixture.CreateTitle();
        var film = new Film(_fixture.CreateTitle()) { Id = _fixture.CreateGuid() };

        // Act
        PostStateCarry.Carry(source, film);

        // Assert
        film.TweetPost.Should().Be(source.TweetPost);
        film.BlueskyPost.Should().Be(source.BlueskyPost);
        film.Tweeted.Should().BeTrue();
        film.BlueskyPosted.Should().BeTrue();
    }

    [Fact(DisplayName =
        "The state recorded for a trailer is null for an episode that was never posted, so the trailer document stays unchanged.")]
    public void post_state_of_an_unposted_episode_is_null()
    {
        // Arrange
        var source = NewEpisode();

        // Act
        var state = SocialPostState.From(source);

        // Assert
        state.Should().BeNull();
    }

    [Fact(DisplayName =
        "A film trailer keeps its post state through a serialise and read round trip with the episode's field names, because the trailer is stored on the film document.")]
    public void a_trailer_post_state_round_trips()
    {
        // Arrange
        var source = NewEpisode();
        source.Posted = true;
        source.TweetPost = _fixture.CreateTitle();
        source.BlueskyPost = _fixture.CreateTitle();
        var trailer = new FilmTrailer
        {
            Id = source.Id, Url = new Uri("https://www.youtube.com/watch?v=VCRf_qazO9s"),
            PostState = SocialPostState.From(source)
        };

        // Act
        var json = JsonSerializer.Serialize(trailer);
        var read = JsonSerializer.Deserialize<FilmTrailer>(json)!;
        var tvJson = JsonSerializer.Serialize(new TvShowTrailer
        {
            Id = source.Id, Url = trailer.Url, PostState = SocialPostState.From(source)
        });

        // Assert
        json.Should().Contain("\"postState\"").And.Contain("\"tweetPost\"").And.Contain("\"blueskyPost\"");
        read.PostState!.Posted.Should().BeTrue();
        read.PostState.TweetPost.Should().Be(source.TweetPost);
        read.PostState.BlueskyPost.Should().Be(source.BlueskyPost);
        tvJson.Should().Contain("\"postState\"");
        JsonSerializer.Serialize(new FilmTrailer { Id = source.Id, Url = trailer.Url }).Should().NotContain("postState");
    }
}
