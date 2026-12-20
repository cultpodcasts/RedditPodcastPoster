using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using Moq.AutoMock;
using RedditPodcastPoster.Configuration.Options;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.Models.Episodes;
using RedditPodcastPoster.Models.Podcasts;
using RedditPodcastPoster.UrlSubmission.Categorisation;
using RedditPodcastPoster.UrlSubmission.Enrichers;
using RedditPodcastPoster.UrlSubmission.Factories;
using RedditPodcastPoster.UrlSubmission.Models;

namespace RedditPodcastPoster.UrlSubmission.Tests.BusinessRules.UrlSubmission;

/// <summary>#1929: a podcast episode created by a URL submit (and so by discovery accept and staged commit) is stamped with Created.</summary>
public class EpisodeFactoryCreatedStampRules
{
    private readonly DomainTestFixture _fixture = new();
    private readonly AutoMocker _mocker = new();
    private readonly Podcast _podcast;

    public EpisodeFactoryCreatedStampRules()
    {
        _podcast = _fixture.CreatePodcast();
        _mocker.Use(Options.Create(new PostingCriteria
        {
            MinimumDuration = TimeSpan.FromMinutes(1),
            TweetDays = 2,
            RedditDays = 2,
            BlueSkyDays = 2,
            CategoriserDays = 2
        }));
        _mocker.Use<ILogger<EpisodeFactory>>(NullLogger<EpisodeFactory>.Instance);
        _mocker.GetMock<IDescriptionHelper>()
            .Setup(x => x.EnrichMissingDescription(It.IsAny<CategorisedItem>()))
            .Returns(string.Empty);
    }

    [Fact(DisplayName =
        "A podcast episode created from a submitted URL is stamped once with a UTC Created taken at creation, because an Apple-URL post is allowed only for an item that has Created (#1929).")]
    public void create_episode_stamps_created_in_utc()
    {
        // Arrange
        var before = DateTime.UtcNow;
        var length = _fixture.CreateDuration();
        var spotifyId = _fixture.CreateSpotifyId();
        var spotify = new CategorisedSpotifyItem(
            _fixture.CreateSpotifyId(), spotifyId, _podcast.Name, string.Empty, string.Empty, _fixture.CreateTitle(),
            string.Empty, DomainTestFixture.UtcToday, length,
            _fixture.DefaultSpotifyUrl(spotifyId), false, null);
        var item = new CategorisedItem(_podcast, [], null, spotify, null, null, null, Service.Spotify);
        var sut = _mocker.CreateInstance<EpisodeFactory>();

        // Act
        var created = sut.CreateEpisode(item);

        // Assert
        created.Created.Should().NotBeNull();
        created.Created!.Value.Kind.Should().Be(DateTimeKind.Utc);
        created.Created.Value.Should().BeOnOrAfter(before).And.BeOnOrBefore(DateTime.UtcNow);
    }
}
