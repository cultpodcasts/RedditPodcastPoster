using Api.Dtos.Extensions;
using FluentAssertions;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.Models.Catalogue;
using RedditPodcastPoster.Models.Films;
using RedditPodcastPoster.Models.TvShows;
using Xunit;

namespace FunctionHost.Tests.BusinessRules.CarriedPostState;

/// <summary>#1903 item 5: a curator sees on a film's or TV show's trailer list that a trailer video was posted.</summary>
public class TrailerPostedStateRules
{
    private readonly DomainTestFixture _fixture = new();

    private Uri VideoUrl() => new($"https://www.youtube.com/watch?v={_fixture.CreateYouTubeId()}");

    private (bool Tweeted, bool Bluesky) FilmTrailerMarks(SocialPostState? state)
    {
        var film = new Film
        {
            Id = _fixture.CreateGuid(), Name = _fixture.CreateTitle(),
            Trailers = [new FilmTrailer { Id = _fixture.CreateGuid(), Title = _fixture.CreateTitle(), Url = VideoUrl(), PostState = state }]
        };
        var trailer = film.ToDto().Trailers!.Single();
        return (trailer.Tweeted, trailer.BlueskyPosted);
    }

    private (bool Tweeted, bool Bluesky) TvShowTrailerMarks(SocialPostState? state)
    {
        var show = new TvShow
        {
            Id = _fixture.CreateGuid(), Name = _fixture.CreateTitle(),
            Trailers =
                [new TvShowTrailer { Id = _fixture.CreateGuid(), Title = _fixture.CreateTitle(), Url = VideoUrl(), PostState = state }]
        };
        var trailer = show.ToDto().Trailers!.Single();
        return (trailer.Tweeted, trailer.BlueskyPosted);
    }

    [Theory(DisplayName =
        "A film or TV show trailer is marked as tweeted or posted to Bluesky when its video was posted there " +
        "before it became a trailer, by post id or by the earlier flag.")]
    [InlineData("post", null, true, false)]
    [InlineData("flag", null, true, false)]
    [InlineData(null, "post", false, true)]
    [InlineData(null, "flag", false, true)]
    [InlineData("post", "post", true, true)]
    public void posted_trailers_are_marked(string? x, string? bluesky, bool tweeted, bool blueskyPosted)
    {
        // Arrange
        var state = new SocialPostState
        {
            TweetPost = x == "post" ? _fixture.CreateTitle() : null,
            OldTweeted = x == "flag" ? true : null,
            BlueskyPost = bluesky == "post" ? _fixture.CreateTitle() : null,
            OldBlueskyPosted = bluesky == "flag" ? true : null
        };

        // Act
        var film = FilmTrailerMarks(state);
        var show = TvShowTrailerMarks(state);

        // Assert
        film.Should().Be((tweeted, blueskyPosted));
        show.Should().Be((tweeted, blueskyPosted));
    }

    [Theory(DisplayName =
        "A trailer that was never posted is not marked: no stored state, or only a Reddit flag or a reason an X " +
        "post was skipped.")]
    [InlineData(false)]
    [InlineData(true)]
    public void unposted_trailers_are_not_marked(bool otherStateOnly)
    {
        // Arrange
        var state = otherStateOnly
            ? new SocialPostState { Posted = true, TweetSkipReason = _fixture.CreateTitle() }
            : null;

        // Act
        var film = FilmTrailerMarks(state);
        var show = TvShowTrailerMarks(state);

        // Assert
        film.Should().Be((false, false));
        show.Should().Be((false, false));
    }
}
