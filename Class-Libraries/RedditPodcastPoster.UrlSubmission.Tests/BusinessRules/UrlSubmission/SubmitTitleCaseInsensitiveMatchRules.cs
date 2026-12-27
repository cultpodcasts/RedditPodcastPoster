using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.Models.Episodes;
using RedditPodcastPoster.Models.Podcasts;
using RedditPodcastPoster.PodcastServices.Abstractions.Models;
using RedditPodcastPoster.UrlSubmission.Categorisation;
using RedditPodcastPoster.UrlSubmission.Matching;
using RedditPodcastPoster.UrlSubmission.Models;

namespace RedditPodcastPoster.UrlSubmission.Tests.BusinessRules.UrlSubmission;

/// <summary>
/// #1973: a Spotify URL submitted to a podcast whose YouTube-created episode has the same title apart from case
/// ('The Zizians: Inside a Trans Death Cult' vs 'The Zizians: Inside a trans death cult') filed a second episode.
/// Title equality is case-insensitive (containment stays case-sensitive, #1888) and culture-invariant; the bars are otherwise unchanged.
/// </summary>
public class SubmitTitleCaseInsensitiveMatchRules
{
    private const string YouTubeTitle = "The Zizians: Inside a Trans Death Cult";
    private const string SpotifyTitle = "The Zizians: Inside a trans death cult";

    private readonly DomainTestFixture _fixture = new();
    private readonly Podcast _podcast;
    private readonly EpisodeHelper _sut = new(NullLogger<EpisodeHelper>.Instance);

    public SubmitTitleCaseInsensitiveMatchRules()
    {
        _podcast = _fixture.CreatePodcast();
    }

    [Theory(DisplayName =
        "A Spotify submit matches a stored YouTube-only episode whose title differs only in case, whatever the " +
        "release gap and length, so the Spotify link enriches that episode and no second episode is created.")]
    [InlineData(0, 0)]
    [InlineData(3, 0)]
    [InlineData(0, 20)]
    public void spotify_submit_matches_youtube_only_episode_with_title_differing_only_in_case(int releaseDays, int extraMinutes)
    {
        // Arrange
        var length = new TimeSpan(0, 58, 12);
        var stored = _fixture.CreateStoredEpisodeWithYouTubeOnly(
            _podcast, DomainTestFixture.UtcAtTime(-10, new TimeSpan(14, 0, 0)), length, YouTubeTitle);
        var item = SpotifySubmit(SpotifyTitle, DomainTestFixture.UtcAtTime(-10 + releaseDays, TimeSpan.Zero),
            length + TimeSpan.FromMinutes(extraMinutes));

        // Act
        var result = _sut.IsMatchingEpisode(stored, item);

        // Assert
        result.Should().BeTrue();
    }

    [Fact(DisplayName =
        "A Spotify submit does not match a stored YouTube-only episode whose title differs in more than case, so " +
        "case-insensitivity does not loosen the match.")]
    public void a_different_title_still_does_not_match()
    {
        // Arrange
        var stored = _fixture.CreateStoredEpisodeWithYouTubeOnly(
            _podcast, DomainTestFixture.UtcAtTime(-10, TimeSpan.Zero), new TimeSpan(0, 58, 12),
            "Something Entirely Unrelated About Gardening");
        var item = SpotifySubmit(SpotifyTitle, DomainTestFixture.UtcAtTime(-10, TimeSpan.Zero), new TimeSpan(0, 58, 12));

        // Act
        var result = _sut.IsMatchingEpisode(stored, item);

        // Assert
        result.Should().BeFalse();
    }

    private CategorisedItem SpotifySubmit(string title, DateTime release, TimeSpan length)
    {
        var spotifyId = _fixture.CreateSpotifyId();
        var spotify = new CategorisedSpotifyItem(
            _fixture.CreateSpotifyId(), spotifyId, _podcast.Name, string.Empty, string.Empty,
            title, string.Empty, release, length, _fixture.DefaultSpotifyUrl(spotifyId), false, null);
        return new CategorisedItem(_podcast, [], null, spotify, null, null, null, Service.Spotify);
    }
}
