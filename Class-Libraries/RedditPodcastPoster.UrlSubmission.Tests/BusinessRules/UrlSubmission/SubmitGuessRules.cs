using FluentAssertions;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.UrlSubmission.Categorisation;
using Xunit;

namespace RedditPodcastPoster.UrlSubmission.Tests.BusinessRules.UrlSubmission;

/// <summary>
/// Staged-submit best guess (#1211 / #1680, proposal §3.3): kind, confidence, reasons and alternatives.
/// </summary>
public class SubmitGuessRules
{
    private readonly DomainTestFixture _fixture = new();

    [Fact(DisplayName =
        "A BBC News page is rejected with the iPlayer / BBC News YouTube message before any other signal is read, " +
        "because BBC news only comes in through iPlayer or the BBC News YouTube channel and nothing is staged for it.")]
    public void bbc_news_page_is_rejected_first()
    {
        // Arrange
        var evidence = Evidence(BbcUrl($"news/articles/{_fixture.CreateGuid():N}"), madeAsFilm: true, series: true);

        // Act
        var guess = SubmitContentClassifier.Guess(evidence);

        // Assert
        guess.Reject.Should().BeTrue();
        guess.RejectionMessage.Should().Be(BbcNewsSubmitRejection.Message);
        guess.Reasons.Should().Equal(SubmitGuessReasons.BbcNewsPage);
    }

    [Fact(DisplayName =
        "A BBC /news/av-embeds/ media embed is not rejected and is guessed as a news report with High confidence, " +
        "because it is iPlayer catalogue and the classifier already files it as news.")]
    public void bbc_news_media_embed_is_a_news_report()
    {
        // Arrange
        var evidence = Evidence(BbcUrl($"news/av-embeds/{_fixture.CreateGuid():N}"));

        // Act
        var guess = SubmitContentClassifier.Guess(evidence);

        // Assert
        guess.Reject.Should().BeFalse();
        guess.ContentKind.Should().Be(SubmitClassification.NewsReport);
        guess.Confidence.Should().Be(SubmitGuessConfidence.High);
        guess.Reasons.Should().Equal(SubmitGuessReasons.BbcNewsMediaEmbed);
    }

    [Fact(DisplayName =
        "A Netflix series /title/ hub is rejected with the series-page message, " +
        "because the guess uses the classifier's rejection unchanged (CLS-002).")]
    public void netflix_title_hub_is_rejected()
    {
        // Arrange
        var evidence = Evidence(new Uri($"https://www.netflix.com/title/{_fixture.CreateGuid():N}"), series: true);

        // Act
        var guess = SubmitContentClassifier.Guess(evidence);

        // Assert
        guess.Reject.Should().BeTrue();
        guess.RejectionMessage.Should().Be(NetflixSeriesHubSubmitRejection.Message);
        guess.Reasons.Should().Equal(SubmitGuessReasons.NetflixTitleHub);
    }

    [Fact(DisplayName =
        "A Discovery+ /show/ hub is rejected with the series-page message, " +
        "because the guess uses the classifier's rejection unchanged (#1587).")]
    public void discovery_plus_show_hub_is_rejected()
    {
        // Arrange
        var evidence = Evidence(new Uri($"https://www.discoveryplus.com/show/{_fixture.CreateGuid():N}"));

        // Act
        var guess = SubmitContentClassifier.Guess(evidence);

        // Assert
        guess.Reject.Should().BeTrue();
        guess.RejectionMessage.Should().Be(DiscoveryPlusSeriesHubSubmitRejection.Message);
        guess.Reasons.Should().Equal(SubmitGuessReasons.DiscoveryPlusShowHub);
    }

    [Theory(DisplayName =
        "A platform URL whose owner is an existing podcast, TV show, news organisation or news show is guessed as " +
        "that parent's kind with High confidence, because submit routes by owner before reading scraped signals.")]
    [InlineData(SubmitGuessOwner.Podcast, SubmitClassification.Episode, SubmitGuessReasons.OwnerPodcast)]
    [InlineData(SubmitGuessOwner.TvShow, SubmitClassification.TvShowEpisode, SubmitGuessReasons.OwnerTvShow)]
    [InlineData(SubmitGuessOwner.NewsOrganisation, SubmitClassification.NewsReport, SubmitGuessReasons.OwnerNewsOrganisation)]
    [InlineData(SubmitGuessOwner.NewsShow, SubmitClassification.NewsReport, SubmitGuessReasons.OwnerNewsShow)]
    public void owner_route_sets_the_kind(SubmitGuessOwner owner, string expectedKind, string expectedReason)
    {
        // Arrange
        var evidence = Evidence(SpotifyUrl(), podcastServiceEpisode: true) with { Owner = owner };

        // Act
        var guess = SubmitContentClassifier.Guess(evidence);

        // Assert
        guess.ContentKind.Should().Be(expectedKind);
        guess.Confidence.Should().Be(SubmitGuessConfidence.High);
        guess.Reasons.Should().Equal(expectedReason);
        guess.Alternatives.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "A Spotify, Apple or YouTube URL whose owner no podcast or parent claims is guessed as a podcast episode with " +
        "Medium confidence, offering news report and TV episode first, so the dialog can steer it to a new parent (R2).")]
    public void unrecognised_platform_owner_is_a_medium_podcast_episode()
    {
        // Arrange
        var evidence = Evidence(SpotifyUrl(), podcastServiceEpisode: true) with { Owner = SubmitGuessOwner.Unrecognised };

        // Act
        var guess = SubmitContentClassifier.Guess(evidence);

        // Assert
        guess.ContentKind.Should().Be(SubmitClassification.Episode);
        guess.Confidence.Should().Be(SubmitGuessConfidence.Medium);
        guess.Reasons.Should().Equal(SubmitGuessReasons.UnrecognisedPlatformOwner);
        guess.Alternatives.Should().Equal(SubmitClassification.NewsReport, SubmitClassification.TvShowEpisode);
    }

    [Fact(DisplayName =
        "A video from a YouTube news-station channel is guessed as a news report with High confidence, " +
        "because the classifier files news-station videos as news.")]
    public void youtube_news_station_is_a_news_report()
    {
        // Arrange
        var evidence = Evidence(YouTubeUrl(), podcastServiceEpisode: true, youTubeNewsStation: true);

        // Act
        var guess = SubmitContentClassifier.Guess(evidence);

        // Assert
        guess.ContentKind.Should().Be(SubmitClassification.NewsReport);
        guess.Confidence.Should().Be(SubmitGuessConfidence.High);
        guess.Reasons.Should().Equal(SubmitGuessReasons.YouTubeNewsStation);
    }

    [Fact(DisplayName =
        "A submit carrying the news signal (a curator-confirmed news kind) is guessed as a news report with High " +
        "confidence, because the classifier files it as news.")]
    public void news_signal_is_a_news_report()
    {
        // Arrange
        var evidence = Evidence(ExampleUrl(), news: true);

        // Act
        var guess = SubmitContentClassifier.Guess(evidence);

        // Assert
        guess.ContentKind.Should().Be(SubmitClassification.NewsReport);
        guess.Confidence.Should().Be(SubmitGuessConfidence.High);
        guess.Reasons.Should().Equal(SubmitGuessReasons.NewsSignal);
    }

    [Fact(DisplayName =
        "A streaming page with a scraped show name is guessed as a TV episode with High confidence, " +
        "because a series name is the classifier's TV signal.")]
    public void scraped_show_name_is_a_tv_episode()
    {
        // Arrange
        var evidence = Evidence(ExampleUrl(), series: true);

        // Act
        var guess = SubmitContentClassifier.Guess(evidence);

        // Assert
        guess.ContentKind.Should().Be(SubmitClassification.TvShowEpisode);
        guess.Confidence.Should().Be(SubmitGuessConfidence.High);
        guess.Reasons.Should().Equal(SubmitGuessReasons.ScrapedShowName);
    }

    [Fact(DisplayName =
        "A BBC iPlayer episode with a scraped show name is a High TV episode with both reasons, " +
        "so the dialog can say why.")]
    public void iplayer_episode_with_show_name_has_both_reasons()
    {
        // Arrange
        var evidence = Evidence(BbcUrl($"iplayer/episode/{_fixture.CreateYouTubeId()}"), series: true);

        // Act
        var guess = SubmitContentClassifier.Guess(evidence);

        // Assert
        guess.ContentKind.Should().Be(SubmitClassification.TvShowEpisode);
        guess.Confidence.Should().Be(SubmitGuessConfidence.High);
        guess.Reasons.Should().Equal(SubmitGuessReasons.ScrapedShowName, SubmitGuessReasons.IplayerEpisode);
    }

    [Fact(DisplayName =
        "A BBC iPlayer episode with no scraped show name and no film signal is still guessed as a TV episode with " +
        "High confidence, because an iPlayer episode page is TV even when the scrape missed the series name.")]
    public void iplayer_episode_without_show_name_is_a_tv_episode()
    {
        // Arrange
        var evidence = Evidence(BbcUrl($"iplayer/episode/{_fixture.CreateYouTubeId()}"));

        // Act
        var guess = SubmitContentClassifier.Guess(evidence);

        // Assert
        guess.ContentKind.Should().Be(SubmitClassification.TvShowEpisode);
        guess.Confidence.Should().Be(SubmitGuessConfidence.High);
        guess.Reasons.Should().Equal(SubmitGuessReasons.IplayerEpisode);
    }

    [Fact(DisplayName =
        "A page made as a film with no show name is guessed as a film with High confidence, " +
        "because madeAsFilm without a series is the classifier's film signal.")]
    public void made_as_film_is_a_film()
    {
        // Arrange
        var evidence = Evidence(ExampleUrl(), madeAsFilm: true);

        // Act
        var guess = SubmitContentClassifier.Guess(evidence);

        // Assert
        guess.ContentKind.Should().Be(SubmitClassification.Film);
        guess.Confidence.Should().Be(SubmitGuessConfidence.High);
        guess.Reasons.Should().Equal(SubmitGuessReasons.MadeAsFilm);
    }

    [Fact(DisplayName =
        "A page made as a film that also has a show name is guessed as a TV episode, " +
        "because the guess keeps the classifier's order (series before film).")]
    public void made_as_film_with_show_name_is_a_tv_episode()
    {
        // Arrange
        var signals = Signals(ExampleUrl(), madeAsFilm: true, series: true);

        // Act
        var guess = SubmitContentClassifier.Guess(new SubmitGuessEvidence(signals));

        // Assert
        guess.ContentKind.Should().Be(SubmitContentClassifier.Classify(signals).ContentKind);
        guess.ContentKind.Should().Be(SubmitClassification.TvShowEpisode);
    }

    [Fact(DisplayName =
        "A BBC Sounds play page is guessed as a podcast episode with High confidence, " +
        "because Sounds is audio catalogue even when a series name was scraped.")]
    public void bbc_sounds_is_a_podcast_episode()
    {
        // Arrange
        var evidence = Evidence(BbcUrl($"sounds/play/{_fixture.CreateYouTubeId()}"), series: true);

        // Act
        var guess = SubmitContentClassifier.Guess(evidence);

        // Assert
        guess.ContentKind.Should().Be(SubmitClassification.Episode);
        guess.Confidence.Should().Be(SubmitGuessConfidence.High);
        guess.Reasons.Should().Equal(SubmitGuessReasons.BbcSoundsPlay);
    }

    [Fact(DisplayName =
        "A Vimeo page is guessed as a podcast episode with Low confidence and needs a curator, offering film, TV " +
        "episode and news report, because Vimeo has no reliable kind signal (CLS-003, Jon §11.7).")]
    public void vimeo_is_a_low_podcast_episode_needing_a_curator()
    {
        // Arrange
        var evidence = Evidence(new Uri($"https://vimeo.com/{_fixture.CreateGuid():N}"));

        // Act
        var guess = SubmitContentClassifier.Guess(evidence);

        // Assert
        guess.ContentKind.Should().Be(SubmitClassification.Episode);
        guess.Confidence.Should().Be(SubmitGuessConfidence.Low);
        guess.RequiresCurator.Should().BeTrue();
        guess.Reasons.Should().Equal(SubmitGuessReasons.VimeoRequiresCurator);
        guess.Alternatives.Should().Equal(
            SubmitClassification.Film, SubmitClassification.TvShowEpisode, SubmitClassification.NewsReport);
    }

    [Fact(DisplayName =
        "A page with no kind signal whose publisher is named like an existing news organisation is guessed as a news " +
        "report with Medium confidence, offering podcast episode, because a publisher name is weaker than a scraped signal.")]
    public void publisher_matching_a_news_organisation_is_a_medium_news_report()
    {
        // Arrange
        var evidence = Evidence(ExampleUrl()) with { PublisherMatchesNewsOrganisation = true };

        // Act
        var guess = SubmitContentClassifier.Guess(evidence);

        // Assert
        guess.ContentKind.Should().Be(SubmitClassification.NewsReport);
        guess.Confidence.Should().Be(SubmitGuessConfidence.Medium);
        guess.Reasons.Should().Equal(SubmitGuessReasons.PublisherMatchesNewsOrganisation);
        guess.Alternatives.Should().Equal(SubmitClassification.Episode);
    }

    [Fact(DisplayName =
        "A publisher named like a news organisation does not override a scraped show name, " +
        "because a scraped signal the classifier reads wins over a name match.")]
    public void publisher_match_does_not_override_a_show_name()
    {
        // Arrange
        var evidence = Evidence(ExampleUrl(), series: true) with { PublisherMatchesNewsOrganisation = true };

        // Act
        var guess = SubmitContentClassifier.Guess(evidence);

        // Assert
        guess.ContentKind.Should().Be(SubmitClassification.TvShowEpisode);
        guess.Confidence.Should().Be(SubmitGuessConfidence.High);
    }

    [Fact(DisplayName =
        "With no signals at all, the guess still preselects a podcast episode but shows Low confidence and offers " +
        "news report, TV episode and film, because Jon chose podcast episode as the no-signal default (§11.7).")]
    public void no_signals_is_a_low_podcast_episode()
    {
        // Arrange
        var evidence = Evidence(ExampleUrl());

        // Act
        var guess = SubmitContentClassifier.Guess(evidence);

        // Assert
        guess.ContentKind.Should().Be(SubmitClassification.Episode);
        guess.Confidence.Should().Be(SubmitGuessConfidence.Low);
        guess.Reject.Should().BeFalse();
        guess.RequiresCurator.Should().BeFalse();
        guess.Reasons.Should().Equal(SubmitGuessReasons.NoSignals);
        guess.Alternatives.Should().Equal(
            SubmitClassification.NewsReport, SubmitClassification.TvShowEpisode, SubmitClassification.Film);
    }

    [Theory(DisplayName =
        "Whenever the classifier finds a definite kind, the guess preselects that same kind, " +
        "because Classify stays the single source of truth for the kind.")]
    [InlineData(false, true, false, false)]
    [InlineData(true, false, false, false)]
    [InlineData(false, false, true, false)]
    [InlineData(false, false, false, true)]
    public void guess_agrees_with_a_definite_classification(bool madeAsFilm, bool series, bool news, bool youTubeNewsStation)
    {
        // Arrange
        var signals = Signals(ExampleUrl(), madeAsFilm: madeAsFilm, series: series, news: news, youTubeNewsStation: youTubeNewsStation);
        var classified = SubmitContentClassifier.Classify(signals);

        // Act
        var guess = SubmitContentClassifier.Guess(new SubmitGuessEvidence(signals));

        // Assert
        guess.ContentKind.Should().Be(classified.ContentKind);
        guess.Confidence.Should().Be(SubmitGuessConfidence.High);
        guess.Reject.Should().Be(classified.Reject);
    }

    private SubmitGuessEvidence Evidence(
        Uri url,
        bool podcastServiceEpisode = false,
        bool madeAsFilm = false,
        bool series = false,
        bool news = false,
        bool youTubeNewsStation = false) =>
        new(Signals(url, podcastServiceEpisode, madeAsFilm, series, news, youTubeNewsStation));

    private static SubmitClassificationSignals Signals(
        Uri url,
        bool podcastServiceEpisode = false,
        bool madeAsFilm = false,
        bool series = false,
        bool news = false,
        bool youTubeNewsStation = false) =>
        new(url, podcastServiceEpisode, madeAsFilm, series, news, youTubeNewsStation);

    private Uri ExampleUrl() => new($"https://example.com/watch/{_fixture.CreateGuid():N}");

    private Uri SpotifyUrl() => new($"https://open.spotify.com/episode/{_fixture.CreateSpotifyId()}");

    private Uri YouTubeUrl() => new($"https://www.youtube.com/watch?v={_fixture.CreateYouTubeId()}");

    private static Uri BbcUrl(string path) => new($"https://www.bbc.co.uk/{path}");
}
