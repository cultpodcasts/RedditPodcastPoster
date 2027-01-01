using System.Linq.Expressions;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using Moq.AutoMock;
using RedditPodcastPoster.Bluesky.Client;
using RedditPodcastPoster.Bluesky.Configuration;
using RedditPodcastPoster.Bluesky.Factories;
using RedditPodcastPoster.Bluesky.Managers;
using RedditPodcastPoster.Bluesky.Models;
using RedditPodcastPoster.Bluesky.Posters;
using RedditPodcastPoster.Configuration.Options;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.Models.Catalogue;
using RedditPodcastPoster.Models.Episodes;
using RedditPodcastPoster.Models.Films;
using RedditPodcastPoster.Models.News;
using RedditPodcastPoster.Models.Podcasts;
using RedditPodcastPoster.Models.Posting;
using RedditPodcastPoster.Models.Services;
using RedditPodcastPoster.Models.TvShows;
using RedditPodcastPoster.People.Resolvers;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using RedditPodcastPoster.SocialPosting.Episodes;
using RedditPodcastPoster.SocialPosting.Factories;
using RedditPodcastPoster.SocialPosting.Templates;
using RedditPodcastPoster.Subjects.HashTags;
using RedditPodcastPoster.Text.Enrichers;
using RedditPodcastPoster.Text.Sanitisers;
using RedditPodcastPoster.Twitter.Builders;
using RedditPodcastPoster.Twitter.Clients;
using RedditPodcastPoster.Twitter.Configuration;
using RedditPodcastPoster.Twitter.Dtos;
using RedditPodcastPoster.Twitter.Managers;
using RedditPodcastPoster.Twitter.Models;
using RedditPodcastPoster.Twitter.Posters;
using RedditPodcastPoster.UrlShortening.Extensions;
using RedditPodcastPoster.UrlShortening.Services;

namespace RedditPodcastPoster.Reddit.Tests.BusinessRules;

/// <summary>
/// Twitter and Bluesky post templates, links and posted-state writes for TV episodes, news reports and films.
/// </summary>
public class CatalogueSocialPostRules
{
    private readonly DomainTestFixture _fixture = new();
    private readonly AutoMocker _mocker = new();

    public CatalogueSocialPostRules()
    {
        // The daily spend guard (#1203) has room by default; its own rules live in TweeterDailySpendGuardRules.
        _mocker.GetMock<IXDailyPostSpendStore>()
            .Setup(x => x.TryReserveAsync(It.IsAny<DateOnly>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);
        _mocker.GetMock<ITextSanitiser>()
            .Setup(x => x.SanitiseTitle(It.IsAny<PostModel>()))
            .ReturnsAsync((PostModel pm) => pm.EpisodeTitle);
        _mocker.GetMock<ITextSanitiser>()
            .Setup(x => x.SanitisePodcastName(It.IsAny<PostModel>()))
            .Returns((PostModel pm) => pm.PodcastName);
        _mocker.GetMock<IHashTagEnricher>()
            .Setup(x => x.AddHashTag(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string?>()))
            .Returns((string input, string _, string? _) => (input, false));
        _mocker.GetMock<IHashTagProvider>()
            .Setup(x => x.GetHashTags(It.IsAny<List<string>>()))
            .ReturnsAsync(new List<HashTag>());
        _mocker.GetMock<IPostModelFactory>()
            .Setup(x => x.ToPostModel(It.IsAny<(PodcastBase, IEnumerable<Episode>)>(), It.IsAny<bool>()))
            .Returns(((PodcastBase Podcast, IEnumerable<Episode> Episodes) pe, bool _) => new PostModel(
                pe.Podcast.Name, string.Empty, string.Empty,
                pe.Episodes.Select(e => new EpisodePost(
                    e.Title, e.Urls.YouTube, e.Urls.Spotify, e.Urls.Apple,
                    e.ReleaseUtc.ToString("d MMM yyyy"), e.Length.ToString(@"\[h\:mm\:ss\]"),
                    e.Description, e.Id.ToString(), e.ReleaseUtc, e.Subjects.ToArray(),
                    e.Urls.BBC, e.Urls.InternetArchive)),
                null, [], []));
        _mocker.GetMock<IPersonGuestHandleResolver>()
            .Setup(x => x.Resolve(It.IsAny<Episode>()))
            .ReturnsAsync((Array.Empty<string>(), Array.Empty<string>()));
        _mocker.Use(Options.Create(new TwitterOptions
        {
            ConsumerKey = "k", ConsumerSecret = "s", AccessToken = "t", AccessTokenSecret = "ts",
            WithEpisodeUrl = true, ShortUrlOnlyWhenShareImage = false
        }));
        _mocker.Use(Options.Create(new BlueskyOptions
        {
            Identifier = "id", Password = "pw", WithEpisodeUrl = true, ShortUrlOnlyWhenShareImage = false,
            ReuseSession = false, MaxFailures = 3, MaxPosts = 2
        }));
        _mocker.Use(Options.Create(new PostingCriteria
        {
            MinimumDuration = TimeSpan.FromMinutes(1), TweetDays = 2, RedditDays = 2, BlueSkyDays = 2,
            CategoriserDays = 2
        }));
        // Real filter behind AutoMocker so catalogue candidates share podcast readiness (incl. YouTube delay) — #1057.
        var realFilter = new PodcastEpisodeFilter(
            Options.Create(new DelayedYouTubePublication { EvaluationThreshold = TimeSpan.FromDays(7) }),
            NullLogger<PodcastEpisodeFilter>.Instance);
        _mocker.GetMock<IPodcastEpisodeFilter>()
            .Setup(x => x.GetMostRecentUntweetedCataloguePlayables(
                It.IsAny<PodcastBase>(), It.IsAny<IEnumerable<Episode>>(), It.IsAny<int>()))
            .Returns((PodcastBase podcast, IEnumerable<Episode> episodes, int days) =>
                realFilter.GetMostRecentUntweetedCataloguePlayables(podcast, episodes, days));
        _mocker.GetMock<IPodcastEpisodeFilter>()
            .Setup(x => x.GetMostRecentBlueskyReadyCataloguePlayables(
                It.IsAny<PodcastBase>(), It.IsAny<IEnumerable<Episode>>(), It.IsAny<int>()))
            .Returns((PodcastBase podcast, IEnumerable<Episode> episodes, int days) =>
                realFilter.GetMostRecentBlueskyReadyCataloguePlayables(podcast, episodes, days));
        // No news show is active unless a test says so (the candidate read always asks the show repository).
        _mocker.GetMock<INewsShowRepository>()
            .Setup(x => x.GetAllBy(It.IsAny<Expression<Func<NewsShow, bool>>>()))
            .Returns(() => Array.Empty<NewsShow>().ToAsyncEnumerable());
    }

    // ---- fixtures -------------------------------------------------------------------------

    private (TvShow Show, TvShowEpisode Episode) CreateTvEpisode(Action<Podcast>? customise = null)
    {
        var podcast = _fixture.CreatePodcast(p =>
        {
            p.Name = "Synthetic Cult Docs";
            p.TwitterHandle = "@synthdocs";
            p.BlueskyHandle = "@synthdocs.example";
            p.HashTag = null;
            p.EnrichmentHashTags = null;
            customise?.Invoke(p);
        });
        var episode = _fixture.CreateStoredEpisodeWithYouTubeOnly(podcast,
            release: DomainTestFixture.UtcDaysAgo(1).AddHours(9), length: TimeSpan.FromMinutes(42),
            title: "Inside the synthetic commune");
        episode.Subjects = [];
        episode.Guests = null;
        var show = CatalogueParentKindMapper.ToTvShow(podcast);
        return (show, CatalogueParentKindMapper.ToTvShowEpisode(episode, show));
    }

    private (NewsOrganisation Organisation, NewsReport Report) CreateNewsReport()
    {
        var podcast = _fixture.CreatePodcast(p =>
        {
            p.Name = "Synthetic Evening News";
            p.TwitterHandle = string.Empty;
            p.BlueskyHandle = "@synthnews.example";
            p.HashTag = null;
            p.EnrichmentHashTags = null;
        });
        var episode = _fixture.CreateStoredEpisodeWithYouTubeOnly(podcast,
            release: DomainTestFixture.UtcDaysAgo(1).AddHours(18), length: TimeSpan.FromMinutes(6),
            title: "Report on a synthetic cult raid");
        episode.Subjects = [];
        episode.Guests = null;
        var organisation = CatalogueParentKindMapper.ToNewsOrganisation(podcast);
        return (organisation, CatalogueParentKindMapper.ToNewsReport(episode, organisation));
    }

    /// <summary>A news report under a show of its organisation, the show with its own handles (distinct from the desk's).</summary>
    private (NewsOrganisation Organisation, NewsShow Show, NewsReport Report) CreateShowNewsReport()
    {
        var (organisation, report) = CreateNewsReport();
        var show = new NewsShow(_fixture.CreateTitleNotContainedIn(organisation.Name))
        {
            Id = _fixture.CreateGuid(),
            NewsOrganisationId = organisation.Id,
            NewsOrganisationName = organisation.Name,
            TwitterHandle = "@synthshow",
            BlueskyHandle = "@synthshow.example",
            Indexing = organisation.Indexing
        };
        report.SetNewsShowProperties(show);
        return (organisation, show, report);
    }

    /// <summary>The organisation is read as recent only when asked; a show is active only when listed.</summary>
    private void SetupShowReportCatalogue(
        NewsOrganisation organisation,
        NewsShow show,
        NewsReport report,
        bool organisationIsRecent,
        bool showIsRecent)
    {
        _mocker.GetMock<ITvShowRepository>()
            .Setup(x => x.GetAllBy(It.IsAny<Expression<Func<TvShow, bool>>>()))
            .Returns(() => Array.Empty<TvShow>().ToAsyncEnumerable());
        _mocker.GetMock<IFilmRepository>()
            .Setup(x => x.GetAllBy(It.IsAny<Expression<Func<Film, bool>>>()))
            .Returns(() => Array.Empty<Film>().ToAsyncEnumerable());
        _mocker.GetMock<INewsOrganisationRepository>()
            .Setup(x => x.GetAllBy(It.IsAny<Expression<Func<NewsOrganisation, bool>>>()))
            .Returns(() => (organisationIsRecent ? new[] { organisation } : []).ToAsyncEnumerable());
        _mocker.GetMock<INewsOrganisationRepository>()
            .Setup(x => x.GetNewsOrganisation(organisation.Id))
            .ReturnsAsync(() => organisation);
        _mocker.GetMock<INewsShowRepository>()
            .Setup(x => x.GetAllBy(It.IsAny<Expression<Func<NewsShow, bool>>>()))
            .Returns(() => (showIsRecent ? new[] { show } : []).ToAsyncEnumerable());
        _mocker.GetMock<INewsShowRepository>()
            .Setup(x => x.GetNewsShow(show.Id))
            .ReturnsAsync(() => show);
        _mocker.GetMock<INewsReportRepository>()
            .Setup(x => x.GetByNewsOrganisationId(organisation.Id, It.IsAny<Expression<Func<NewsReport, bool>>>()))
            .Returns(() => new[] { report }.ToAsyncEnumerable());
    }

    private Film CreateFilm(CatalogueRelease? release = null, TimeSpan? length = null)
    {
        var podcast = _fixture.CreatePodcast(p =>
        {
            p.Name = "Synthetic Film Uploads";
            p.TwitterHandle = "@synthfilms";
            p.BlueskyHandle = null;
            p.HashTag = null;
            p.EnrichmentHashTags = null;
        });
        var episode = _fixture.CreateStoredEpisodeWithYouTubeOnly(podcast,
            release: DomainTestFixture.UtcDaysAgo(1).AddHours(12), length: length ?? TimeSpan.FromMinutes(95),
            title: "The Synthetic Prophet");
        episode.Subjects = [];
        episode.Guests = null;
        var film = CatalogueParentKindMapper.ToFilm(podcast, episode);
        if (release is not null)
        {
            film.SetRelease(release);
        }

        return film;
    }

    /// <summary>
    /// YouTube-authority news report still inside (or not subject to) a publishing delay window.
    /// Release is wall-clock relative to <see cref="DateTime.UtcNow"/> (not <c>UtcDaysAgo(0)</c>):
    /// a midnight-based release of today−2h plus a 1-day delay expires at ~22:00 UTC and flakes
    /// after that (CI failure at 23:02 UTC on run 42713443340). Matches PodcastExtensionsTests.
    /// </summary>
    private (NewsOrganisation Organisation, NewsReport Report) CreateYouTubeNewsReportWithPublishingOffset(
        long youTubePublicationOffsetTicks)
    {
        var podcast = _fixture.CreateYouTubeReleaseAuthorityPodcast(
            _fixture.CreateYouTubeChannelId(),
            youTubePublicationOffsetTicks,
            spotifyShowId: _fixture.CreateSpotifyId());
        podcast.TwitterHandle = string.Empty;
        podcast.BlueskyHandle = "@synthnews.example";
        podcast.HashTag = null;
        podcast.EnrichmentHashTags = null;
        var organisation = CatalogueParentKindMapper.ToNewsOrganisation(podcast);
        organisation.LatestReleased = DomainTestFixture.UtcDaysAgo(0);
        var episode = _fixture.CreateStoredEpisodeWithYouTubeOnly(
            podcast,
            release: DateTime.UtcNow.AddHours(-2),
            length: TimeSpan.FromMinutes(30),
            title: _fixture.CreateTitle());
        episode.Subjects = [];
        episode.Guests = null;
        var report = CatalogueParentKindMapper.ToNewsReport(episode, organisation);
        return (organisation, report);
    }

    private void SetupNewsReportOnlyCatalogue(NewsOrganisation organisation, NewsReport report)
    {
        _mocker.GetMock<ITvShowRepository>()
            .Setup(x => x.GetAllBy(It.IsAny<Expression<Func<TvShow, bool>>>()))
            .Returns(() => Array.Empty<TvShow>().ToAsyncEnumerable());
        _mocker.GetMock<INewsOrganisationRepository>()
            .Setup(x => x.GetAllBy(It.IsAny<Expression<Func<NewsOrganisation, bool>>>()))
            .Returns(() => new[] { organisation }.ToAsyncEnumerable());
        _mocker.GetMock<INewsReportRepository>()
            .Setup(x => x.GetByNewsOrganisationId(organisation.Id, It.IsAny<Expression<Func<NewsReport, bool>>>()))
            .Returns(() => new[] { report }.ToAsyncEnumerable());
        _mocker.GetMock<IFilmRepository>()
            .Setup(x => x.GetAllBy(It.IsAny<Expression<Func<Film, bool>>>()))
            .Returns(() => Array.Empty<Film>().ToAsyncEnumerable());
    }

    private static string[] Lines(string post) =>
        post.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);

    // ---- projection and link -------------------------------------------------------------

    [Fact(DisplayName =
        "When a TV episode is projected for social posting, then it keeps the show's name and handles and is marked as a TV episode, because the templates use the show where a podcast would be.")]
    public void tv_projection_uses_the_show_as_the_parent()
    {
        // Arrange
        var (show, tvEpisode) = CreateTvEpisode();

        // Act
        var item = CatalogueParentKindMapper.ToPostProjection(tvEpisode, show);

        // Assert
        item.ContentKind.Should().Be("TvShowEpisode");
        item.IsCataloguePlayable.Should().BeTrue();
        item.Podcast.Id.Should().Be(show.Id);
        item.Podcast.Name.Should().Be(show.Name);
        item.Podcast.TwitterHandle.Should().Be(show.TwitterHandle);
        item.Episode.Id.Should().Be(tvEpisode.Id);
        item.Episode.PodcastId.Should().Be(show.Id);
        item.Episode.Title.Should().Be(tvEpisode.Title);
        item.Episode.Services.Should().NotBeNull().And.HaveCount(tvEpisode.Services!.Count);
    }

    [Fact(DisplayName =
        "When a news report is projected for social posting, then the projection podcast carries YouTube publishing delay and release authority from the organisation's Indexing, because catalogue readiness must use the same delay as podcast episodes.")]
    public void news_projection_carries_indexing_youtube_delay()
    {
        // Arrange
        var delay = TimeSpan.FromDays(1);
        var podcast = _fixture.CreateYouTubeReleaseAuthorityPodcast(
            _fixture.CreateYouTubeChannelId(),
            delay.Ticks,
            spotifyShowId: _fixture.CreateSpotifyId());
        var organisation = CatalogueParentKindMapper.ToNewsOrganisation(podcast);
        var episode = _fixture.CreateStoredEpisodeWithYouTubeOnly(podcast,
            release: DomainTestFixture.UtcDaysAgo(0).AddHours(2),
            length: _fixture.CreateDuration());
        var report = CatalogueParentKindMapper.ToNewsReport(episode, organisation);

        // Act
        var item = CatalogueParentKindMapper.ToPostProjection(report, organisation);

        // Assert
        item.ContentKind.Should().Be("NewsReport");
        item.Podcast.YouTubePublicationOffset.Should().Be(delay.Ticks);
        item.Podcast.ReleaseAuthority.Should().Be(Service.YouTube);
        item.Podcast.SpotifyId.Should().Be(podcast.SpotifyId);
        item.Podcast.YouTubeChannelId.Should().Be(podcast.YouTubeChannelId);
    }

    [Fact(DisplayName =
        "When a podcast episode pair is created, then it is not a catalogue playable, because podcast posts must keep their existing behaviour.")]
    public void podcast_pair_is_not_a_catalogue_playable()
    {
        // Arrange
        var podcast = _fixture.CreatePodcast();
        var episode = _fixture.CreateStoredEpisode(podcast);

        // Act
        var item = new PodcastEpisode(podcast, episode);

        // Assert
        item.ContentKind.Should().BeNull();
        item.IsCataloguePlayable.Should().BeFalse();
    }

    [Fact(DisplayName =
        "When a site link is built, then TV and news use the parent name as the slug and a film uses its own name, each with the kind's route and prefixed short id, because that matches the website's cataloguePlayableLink.")]
    public void site_link_matches_the_website_routes()
    {
        // Arrange
        var (show, tvEpisode) = CreateTvEpisode();
        var (organisation, report) = CreateNewsReport();
        var film = CreateFilm();

        // Act
        var tv = CataloguePlayableSiteLink.For(CatalogueParentKindMapper.ToPostProjection(tvEpisode, show));
        var news = CataloguePlayableSiteLink.For(CatalogueParentKindMapper.ToPostProjection(report, organisation));
        var filmLink = CataloguePlayableSiteLink.For(CatalogueParentKindMapper.ToPostProjection(film));

        // Assert
        tv.AbsoluteUri.Should().Be("https://cultpodcasts.com" +
                                  CatalogueShortId.PlayablePath(show.Name, tvEpisode.Id, "TvShowEpisode"));
        tv.AbsolutePath.Should().StartWith("/tv/Synthetic%20Cult%20Docs/");
        news.AbsolutePath.Should().StartWith("/news/Synthetic%20Evening%20News/");
        filmLink.AbsolutePath.Should().StartWith("/film/The%20Synthetic%20Prophet/");
        CatalogueShortId.TryDecode(tv.Segments[^1], out var tvId, out var tvKind).Should().BeTrue();
        tvId.Should().Be(tvEpisode.Id);
        tvKind.Should().Be("TvShowEpisode");
    }

    [Fact(DisplayName =
        "When a news report sits under a show, then the site link is nested under its outlet, /news/{outlet}/{show}/{shortId}, because #1652 makes the organisation the first segment and the flat /news/{show}/{shortId} is never generated.")]
    public void site_link_nests_show_reports_under_their_outlet()
    {
        // Arrange
        var (organisation, report) = CreateNewsReport();
        var showName = _fixture.CreateTitle();
        var show = new NewsShow(showName) { Id = _fixture.CreateGuid() };
        report.SetNewsShowProperties(show);

        // Act
        var link = CataloguePlayableSiteLink.For(CatalogueParentKindMapper.ToPostProjection(report, show));

        // Assert
        link.AbsoluteUri.Should().Be("https://cultpodcasts.com" +
                                    CatalogueShortId.NewsShowReportPath(organisation.Name, showName, report.Id));
        link.AbsolutePath.Should().StartWith(
            "/news/" + Uri.EscapeDataString(organisation.Name) + "/" + Uri.EscapeDataString(showName) + "/");
        link.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries).Should().HaveCount(4);
    }

    [Fact(DisplayName =
        "When a desk news report has no show, then the site link stays /news/{outlet}/{shortId}, because #1652 nests only reports under a show.")]
    public void site_link_keeps_desk_reports_under_the_outlet_only()
    {
        // Arrange
        var (organisation, report) = CreateNewsReport();

        // Act
        var link = CataloguePlayableSiteLink.For(CatalogueParentKindMapper.ToPostProjection(report, organisation));

        // Assert
        link.AbsoluteUri.Should().Be("https://cultpodcasts.com" +
                                    CatalogueShortId.PlayablePath(organisation.Name, report.Id, "NewsReport"));
        link.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries).Should().HaveCount(3);
    }

    [Fact(DisplayName =
        "When the live organisation name is passed for a show report, then the nested link uses it rather than the report's denormalised name, because a rename may not have reached the report yet.")]
    public void site_link_prefers_the_live_organisation_name_for_show_reports()
    {
        // Arrange
        var (_, report) = CreateNewsReport();
        var show = new NewsShow(_fixture.CreateTitle()) { Id = _fixture.CreateGuid() };
        report.SetNewsShowProperties(show);
        var liveOrganisationName = _fixture.CreateTitle();

        // Act
        var link = CataloguePlayableSiteLink.For(
            CatalogueParentKindMapper.ToPostProjection(report, show, liveOrganisationName));

        // Assert
        link.AbsolutePath.Should().StartWith("/news/" + Uri.EscapeDataString(liveOrganisationName) + "/");
    }

    [Fact(DisplayName =
        "When a show report has no organisation name anywhere, then building its site link throws, because the flat /news/{show}/{shortId} must never be emitted as a fallback.")]
    public void site_link_refuses_a_show_report_with_no_outlet()
    {
        // Arrange
        var (_, report) = CreateNewsReport();
        var show = new NewsShow(_fixture.CreateTitle()) { Id = _fixture.CreateGuid() };
        report.SetNewsShowProperties(show);
        report.NewsOrganisationName = null;

        // Act
        var act = () => CataloguePlayableSiteLink.For(CatalogueParentKindMapper.ToPostProjection(report, show));

        // Assert
        act.Should().Throw<InvalidOperationException>();
    }

    [Fact(DisplayName =
        "When a news report sits under a show, then its short id is still the news-prefixed one (kind NewsReport, " +
        "not the unprefixed podcast id and not a new kind), because #1616 adds a parent level, not a content kind, " +
        "and existing news short links must keep decoding.")]
    public void show_report_short_id_keeps_the_news_prefix()
    {
        // Arrange
        var (_, report) = CreateNewsReport();
        var show = new NewsShow(_fixture.CreateTitle()) { Id = _fixture.CreateGuid() };
        report.SetNewsShowProperties(show);

        // Act
        var link = CataloguePlayableSiteLink.For(CatalogueParentKindMapper.ToPostProjection(report, show));
        var shortId = link.AbsolutePath.Split('/').Last();
        var decoded = CatalogueShortId.TryDecode(shortId, out var decodedId, out var decodedKind);

        // Assert
        shortId.Should().Be(CatalogueShortId.Encode(report.Id, CatalogueShortId.NewsReport));
        shortId.Should().NotBe(CatalogueShortId.Encode(report.Id, "Episode"));
        decoded.Should().BeTrue();
        decodedId.Should().Be(report.Id);
        decodedKind.Should().Be(CatalogueShortId.NewsReport);
    }

    [Fact(DisplayName =
        "When a site link is asked for a podcast episode, then it throws, because podcast posts keep the KV short link.")]
    public void site_link_rejects_podcast_episodes()
    {
        // Arrange
        var podcast = _fixture.CreatePodcast();
        var item = new PodcastEpisode(podcast, _fixture.CreateStoredEpisode(podcast));

        // Act
        var act = () => CataloguePlayableSiteLink.For(item);

        // Assert
        act.Should().Throw<ArgumentException>();
    }

    // ---- templates ---------------------------------------------------------------------------

    [Fact(DisplayName =
        "When a TV episode is tweeted, then the post names the show with its handle and ends with the /tv site link even with one service and no subjects, because the kind page is the item's home.")]
    public async Task tv_tweet_names_the_show_and_links_the_tv_page()
    {
        // Arrange
        var (show, tvEpisode) = CreateTvEpisode();
        var item = CatalogueParentKindMapper.ToPostProjection(tvEpisode, show);
        var siteLink = CataloguePlayableSiteLink.For(item);
        var sut = _mocker.CreateInstance<TweetBuilder>();

        // Act
        var tweet = await sut.BuildTweet(item, siteLink);

        // Assert
        var lines = Lines(tweet);
        lines[0].Should().Be($"\"{tvEpisode.Title}\"");
        lines[1].Should().Be($"{show.Name} {show.TwitterHandle}");
        tweet.Should().Contain(item.Episode.Urls.YouTube!.ToString());
        lines[^1].Should().Be(siteLink.AbsoluteUri);
        tweet.Should().NotContain("Synthetic Cult Docs/", "a space in the slug must stay percent-encoded in the link");
    }

    [Fact(DisplayName =
        "When a film with a year-only release is tweeted, then there is no parent-name line and the release shows only the year, because a film has no parent and its release has no day.")]
    public async Task film_tweet_has_no_parent_line_and_a_year_only_release()
    {
        // Arrange
        var film = CreateFilm(CatalogueRelease.FromYear(1998));
        var item = CatalogueParentKindMapper.ToPostProjection(film);
        var siteLink = CataloguePlayableSiteLink.For(item);
        var sut = _mocker.CreateInstance<TweetBuilder>();

        // Act
        var tweet = await sut.BuildTweet(item, siteLink);

        // Assert
        var lines = Lines(tweet);
        lines[0].Should().Be($"\"{film.Name}\"");
        lines[1].Should().Be(film.TwitterHandle);
        lines[2].Should().Be("1998 [1:35:00]");
        tweet.Should().NotContain("1 Jan 1998");
        tweet.Should().NotContain("Synthetic Film Uploads");
        lines[^1].Should().Be(siteLink.AbsoluteUri);
    }

    [Fact(DisplayName =
        "When a film has no known length, then the release line leaves the length out, because a zero length would be wrong.")]
    public async Task film_tweet_omits_an_unknown_length()
    {
        // Arrange
        var film = CreateFilm(CatalogueRelease.FromDate(new DateOnly(2003, 4, 9)), TimeSpan.Zero);
        var item = CatalogueParentKindMapper.ToPostProjection(film);
        var sut = _mocker.CreateInstance<TweetBuilder>();

        // Act
        var tweet = await sut.BuildTweet(item, CataloguePlayableSiteLink.For(item));

        // Assert
        Lines(tweet).Should().Contain("9 Apr 2003");
        tweet.Should().NotContain("[0:00:00]");
    }

    [Fact(DisplayName =
        "When a news report is posted to Bluesky, then the post names the organisation with its handle and includes the /news site link, because news reports link to their kind page.")]
    public async Task news_bluesky_post_names_the_organisation_and_links_the_news_page()
    {
        // Arrange
        var (organisation, report) = CreateNewsReport();
        var item = CatalogueParentKindMapper.ToPostProjection(report, organisation);
        var siteLink = CataloguePlayableSiteLink.For(item);
        var sut = _mocker.CreateInstance<BlueskyEmbedCardPostFactory>();

        // Act
        var post = await sut.Create(item, siteLink);

        // Assert
        var lines = Lines(post.Text);
        lines[0].Should().Be($"\"{report.Title}\"");
        lines[1].Should().Be($"{organisation.Name} {organisation.BlueskyHandle}");
        lines.Should().Contain(siteLink.AbsoluteUri);
        post.Url.Should().Be(item.Episode.Urls.YouTube);
    }

    [Fact(DisplayName =
        "When a film is posted to Bluesky, then there is no parent-name line, because a film has no parent.")]
    public async Task film_bluesky_post_has_no_parent_line()
    {
        // Arrange
        var film = CreateFilm(CatalogueRelease.FromYear(2011));
        var item = CatalogueParentKindMapper.ToPostProjection(film);
        var sut = _mocker.CreateInstance<BlueskyEmbedCardPostFactory>();

        // Act
        var post = await sut.Create(item, CataloguePlayableSiteLink.For(item));

        // Assert
        var lines = Lines(post.Text);
        lines[0].Should().Be($"\"{film.Name}\"");
        lines[1].Should().StartWith("2011");
        post.Text.Should().NotContain("Synthetic Film Uploads");
        post.Text.Should().Contain("/film/");
    }

    [Fact(DisplayName =
        "When a podcast episode with one service and no subjects is tweeted, then the short link is still left off, because podcast templates are unchanged.")]
    public async Task podcast_tweet_is_unchanged()
    {
        // Arrange
        var podcast = _fixture.CreatePodcast(p => { p.HashTag = null; p.EnrichmentHashTags = null; });
        var episode = _fixture.CreateStoredEpisodeWithYouTubeOnly(podcast);
        episode.Subjects = [];
        episode.Guests = null;
        var shortUrl = new Uri($"https://s.cultpodcasts.com/{_fixture.CreateGuid():N}");
        var sut = _mocker.CreateInstance<TweetBuilder>();

        // Act
        var tweet = await sut.BuildTweet(new PodcastEpisode(podcast, episode), shortUrl);

        // Assert
        tweet.Should().NotContain(shortUrl.ToString());
        Lines(tweet)[1].Should().StartWith(podcast.Name);
        Lines(tweet)[2].Should().Be(
            $"{episode.ReleaseUtc.ToString(TweetBuilder.ReleaseFormat)} {episode.Length.ToString(TweetBuilder.LengthFormat, System.Globalization.CultureInfo.InvariantCulture)}");
    }

    // ---- removal matches what the templates built ------------------------------------------

    /// <summary>What the Twitter API returns: links in the text become t.co, the originals are in the entities.</summary>
    private static Tweet AsReturnedByTwitter(string tweetText)
    {
        var urls = System.Text.RegularExpressions.Regex.Matches(tweetText, @"https?://\S+")
            .Select(m => m.Value).ToArray();
        var text = urls.Aggregate(tweetText, (current, url) => current.Replace(url, "https://t.co/synthetic"));
        return new Tweet
        {
            Id = "1", Text = text,
            Entities = new TweetEntities { Urls = urls.Select(u => new TweetUrlEntity { ExpandedUrl = u }).ToArray() }
        };
    }

    [Fact(DisplayName =
        "When a TV episode's tweet is looked up for removal, then the tweet built by the template matches, because the remover uses the same release line and site link as the template.")]
    public async Task tv_tweet_round_trips_to_its_removal_fingerprint()
    {
        // Arrange
        var (show, tvEpisode) = CreateTvEpisode();
        var item = CatalogueParentKindMapper.ToPostProjection(tvEpisode, show);
        var tweet = AsReturnedByTwitter(
            await _mocker.CreateInstance<TweetBuilder>().BuildTweet(item, CataloguePlayableSiteLink.For(item)));
        var sut = SocialPostRemovalFingerprint.For(item);

        // Act
        var matches = sut.Matches(tweet.Text, tweet.ExpandedUrls());

        // Assert
        matches.Should().BeTrue();
    }

    [Fact(DisplayName =
        "When a news report with no known length was posted without its site link, then the text still matches, because the fingerprint uses the template's release line without a [0:00:00] length.")]
    public async Task zero_length_news_report_matches_on_the_release_line()
    {
        // Arrange
        var (organisation, report) = CreateNewsReport();
        report.Length = TimeSpan.Zero;
        var item = CatalogueParentKindMapper.ToPostProjection(report, organisation);
        var text = await _mocker.CreateInstance<TweetBuilder>().BuildTweet(item, null);
        var sut = SocialPostRemovalFingerprint.For(item);

        // Act
        var matches = sut.Matches(text);

        // Assert
        text.Should().NotContain("[0:00:00]");
        matches.Should().BeTrue();
    }

    [Fact(DisplayName =
        "When a year-only film's tweet is looked up for removal, then it matches through the film's site link in the tweet's expanded URLs, because the title can't be rebuilt and the release shows only the year.")]
    public async Task year_only_film_tweet_matches_on_its_site_link()
    {
        // Arrange
        var film = CreateFilm(CatalogueRelease.FromYear(1998));
        var item = CatalogueParentKindMapper.ToPostProjection(film);
        var tweet = AsReturnedByTwitter(
            await _mocker.CreateInstance<TweetBuilder>().BuildTweet(item, CataloguePlayableSiteLink.For(item)));
        var sut = SocialPostRemovalFingerprint.For(item);

        // Act
        var matches = sut.Matches(tweet.Text, tweet.ExpandedUrls());

        // Assert
        tweet.Text.Should().NotContain("/film/");
        matches.Should().BeTrue();
    }

    [Fact(DisplayName =
        "When a zero-length film's Bluesky post is looked up for removal, then it matches through the site link in the post text, because Bluesky keeps the full link in the text.")]
    public async Task zero_length_film_bluesky_post_matches_on_its_site_link()
    {
        // Arrange
        var film = CreateFilm(CatalogueRelease.FromDate(new DateOnly(2003, 4, 9)), TimeSpan.Zero);
        var item = CatalogueParentKindMapper.ToPostProjection(film);
        var post = await _mocker.CreateInstance<BlueskyEmbedCardPostFactory>()
            .Create(item, CataloguePlayableSiteLink.For(item));
        var sut = SocialPostRemovalFingerprint.For(item);

        // Act
        var matches = sut.Matches(post.Text);

        // Assert
        matches.Should().BeTrue();
    }

    [Fact(DisplayName =
        "When another film's tweet is checked, then it does not match, because the site link carries each film's own short id.")]
    public async Task another_films_tweet_does_not_match()
    {
        // Arrange
        var film = CreateFilm(CatalogueRelease.FromYear(1998));
        var other = CreateFilm(CatalogueRelease.FromYear(1998));
        var otherItem = CatalogueParentKindMapper.ToPostProjection(other);
        var tweet = AsReturnedByTwitter(
            await _mocker.CreateInstance<TweetBuilder>().BuildTweet(otherItem, CataloguePlayableSiteLink.For(otherItem)));
        var sut = SocialPostRemovalFingerprint.For(CatalogueParentKindMapper.ToPostProjection(film));

        // Act
        var matches = sut.Matches(tweet.Text, tweet.ExpandedUrls());

        // Assert
        matches.Should().BeFalse();
    }

    [Fact(DisplayName =
        "When a podcast episode's tweet is looked up for removal, then it matches on name, date and length as before, because podcast removal is unchanged.")]
    public async Task podcast_tweet_still_matches_its_fingerprint()
    {
        // Arrange
        var podcast = _fixture.CreatePodcast(p => { p.HashTag = null; p.EnrichmentHashTags = null; });
        var episode = _fixture.CreateStoredEpisodeWithYouTubeOnly(podcast);
        episode.Subjects = [];
        episode.Guests = null;
        var item = new PodcastEpisode(podcast, episode);
        var text = await _mocker.CreateInstance<TweetBuilder>().BuildTweet(item, null);
        var sut = SocialPostRemovalFingerprint.For(item);

        // Act
        var matches = sut.Matches(text);

        // Assert
        matches.Should().BeTrue();
        sut.SiteLinkShortId.Should().BeNull();
    }

    [Fact(DisplayName =
        "When a year-only film is un-tweeted, then the tweet manager deletes the film's tweet, because it matches on the film's site link and not the podcast date format.")]
    public async Task tweet_manager_removes_a_year_only_film_tweet()
    {
        // Arrange
        var film = CreateFilm(CatalogueRelease.FromYear(1998), TimeSpan.Zero);
        var item = CatalogueParentKindMapper.ToPostProjection(film);
        var tweet = AsReturnedByTwitter(
            await _mocker.CreateInstance<TweetBuilder>().BuildTweet(item, CataloguePlayableSiteLink.For(item)));
        var unrelated = new Tweet { Id = "2", Text = "\"Something else\"\n1998\nhttps://t.co/other" };
        _mocker.GetMock<ITwitterClient>()
            .Setup(x => x.GetTimelineSince(It.IsAny<DateTimeOffset>(), It.IsAny<DateTimeOffset?>(), null,
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new GetTweetsResponseWrapper(GetTweetsState.Retrieved, [unrelated, tweet]));
        _mocker.GetMock<ITwitterClient>()
            .Setup(x => x.DeleteTweetById(tweet.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(DeleteTweetState.Deleted);
        var sut = _mocker.CreateInstance<TweetManager>();

        // Act
        var result = await sut.RemoveTweet(item);

        // Assert
        result.Should().Be(RemoveTweetState.Deleted);
        _mocker.GetMock<ITwitterClient>()
            .Verify(x => x.DeleteTweetById(unrelated.Id, It.IsAny<CancellationToken>()), Times.Never);
    }

    // ---- posted state ------------------------------------------------------------------------

    [Fact(DisplayName =
        "When a TV episode tweet is sent, then the tweeted flag is written through the catalogue writer and no podcast episode is saved, because a projection must never land in the episodes container.")]
    public async Task tv_tweet_marks_the_tv_episode_not_an_episode()
    {
        // Arrange
        var (show, tvEpisode) = CreateTvEpisode();
        var item = CatalogueParentKindMapper.ToPostProjection(tvEpisode, show);
        _mocker.GetMock<ITweetBuilder>()
            .Setup(x => x.BuildTweet(item, It.IsAny<Uri?>(), It.IsAny<bool>()))
            .ReturnsAsync("tweet");
        _mocker.GetMock<ITwitterClient>()
            .Setup(x => x.Send("tweet", It.IsAny<CancellationToken>()))
            .ReturnsAsync(new PostTweetResponse(TweetSendStatus.Sent));
        var sut = _mocker.CreateInstance<TweetPoster>();

        // Act
        await sut.PostTweet(item, CataloguePlayableSiteLink.For(item));

        // Assert
        _mocker.GetMock<ICataloguePlayableSocialPosts>().Verify(x => x.MarkTweeted(item, null), Times.Once);
        _mocker.GetMock<IEpisodeRepository>().Verify(x => x.Save(It.IsAny<Episode>()), Times.Never);
    }

    [Fact(DisplayName =
        "When a podcast episode tweet is sent, then the episode is saved as before and the catalogue writer is not used, because podcast posting is unchanged.")]
    public async Task podcast_tweet_still_saves_the_episode()
    {
        // Arrange
        var podcast = _fixture.CreatePodcast();
        var item = new PodcastEpisode(podcast, _fixture.CreateStoredEpisode(podcast));
        _mocker.GetMock<ITweetBuilder>()
            .Setup(x => x.BuildTweet(item, It.IsAny<Uri?>(), It.IsAny<bool>()))
            .ReturnsAsync("tweet");
        _mocker.GetMock<ITwitterClient>()
            .Setup(x => x.Send("tweet", It.IsAny<CancellationToken>()))
            .ReturnsAsync(new PostTweetResponse(TweetSendStatus.Sent));
        var sut = _mocker.CreateInstance<TweetPoster>();

        // Act
        await sut.PostTweet(item, null);

        // Assert
        _mocker.GetMock<IEpisodeRepository>().Verify(x => x.Save(It.Is<Episode>(e => e.Tweeted)), Times.Once);
        _mocker.GetMock<ICataloguePlayableSocialPosts>()
            .Verify(x => x.MarkTweeted(It.IsAny<PodcastEpisode>(), It.IsAny<string?>()), Times.Never);
    }

    [Fact(DisplayName =
        "When a film is posted to Bluesky, then its AT URI is written through the catalogue writer and no podcast episode is saved, because the film document owns the post state.")]
    public async Task film_bluesky_post_marks_the_film()
    {
        // Arrange
        const string atUri = "at://did:plc:synthetic/app.bsky.feed.post/film";
        var item = CatalogueParentKindMapper.ToPostProjection(CreateFilm());
        _mocker.GetMock<IBlueskyEmbedCardPostFactory>()
            .Setup(x => x.Create(item, It.IsAny<Uri?>(), It.IsAny<bool>()))
            .ReturnsAsync(new BlueskyEmbedCardPost("text", item.Episode.Urls.YouTube!, Service.YouTube));
        _mocker.GetMock<IBlueskyFeedClient>()
            .Setup(x => x.PostOpenGraphCard(It.IsAny<string>(), It.IsAny<Uri>(), It.IsAny<string>(), It.IsAny<Uri?>()))
            .ReturnsAsync(atUri);
        var sut = _mocker.CreateInstance<BlueskyPoster>();

        // Act
        var status = await sut.Post(item, CataloguePlayableSiteLink.For(item));

        // Assert
        status.Should().Be(BlueskySendStatus.Success);
        _mocker.GetMock<ICataloguePlayableSocialPosts>().Verify(x => x.MarkBlueskyPosted(item, atUri), Times.Once);
        _mocker.GetMock<IEpisodeRepository>().Verify(x => x.Save(It.IsAny<Episode>()), Times.Never);
    }

    // ---- run orchestration -------------------------------------------------------------------

    [Fact(DisplayName =
        "When no podcast episode is waiting to be tweeted, then a waiting TV episode is tweeted with its /tv site link and the podcast shortener is not used, because the KV short link is podcast-shaped.")]
    public async Task tweeter_falls_back_to_a_catalogue_item_with_its_site_link()
    {
        // Arrange
        var (show, tvEpisode) = CreateTvEpisode();
        var item = CatalogueParentKindMapper.ToPostProjection(tvEpisode, show);
        _mocker.GetMock<IPodcastEpisodeProvider>()
            .Setup(x => x.GetUntweetedPodcastEpisodes(It.IsAny<bool>(),
                It.IsAny<IReadOnlyList<PodcastEpisode>?>()))
            .ReturnsAsync([]);
        _mocker.GetMock<ICataloguePlayableSocialPosts>().Setup(x => x.GetUntweeted()).ReturnsAsync([item]);
        _mocker.GetMock<ITweetPoster>()
            .Setup(x => x.PostTweet(item, It.IsAny<Uri?>(), It.IsAny<bool>()))
            .ReturnsAsync(new PostTweetResponse(TweetSendStatus.Sent));
        var sut = _mocker.CreateInstance<Tweeter>();

        // Act
        await sut.Tweet(youTubeRefreshed: true);

        // Assert
        _mocker.GetMock<ITweetPoster>()
            .Verify(x => x.PostTweet(item, CataloguePlayableSiteLink.For(item), false), Times.Once);
        _mocker.GetMock<IShortnerService>()
            .Verify(x => x.Write(It.IsAny<PodcastEpisode>(), It.IsAny<bool>()), Times.Never);
    }

    [Fact(DisplayName =
        "When a podcast episode is newer than every catalogue item and the run sends one tweet, then the catalogue is still read but only the podcast episode is tweeted, because podcast episodes and catalogue playables are ranked together (D5, #1989).")]
    public async Task tweeter_prefers_podcast_episodes()
    {
        // Arrange
        var podcast = _fixture.CreatePodcast();
        var podcastItem = new PodcastEpisode(podcast,
            _fixture.CreateStoredEpisode(podcast, e => e.ReleaseUtc = DomainTestFixture.UtcToday.AddHours(-1)));
        var olderFilm = new PodcastEpisode(podcast,
                _fixture.CreateStoredEpisode(podcast, e => e.ReleaseUtc = DomainTestFixture.UtcToday.AddHours(-5)))
            { ContentKind = nameof(RedditPodcastPoster.Models.ContentKinds.ContentKind.Film) };
        _mocker.GetMock<IPodcastEpisodeProvider>()
            .Setup(x => x.GetUntweetedPodcastEpisodes(It.IsAny<bool>(),
                It.IsAny<IReadOnlyList<PodcastEpisode>?>()))
            .ReturnsAsync([podcastItem]);
        _mocker.GetMock<ICataloguePlayableSocialPosts>().Setup(x => x.GetUntweeted()).ReturnsAsync([olderFilm]);
        _mocker.GetMock<IShortnerService>()
            .Setup(x => x.Write(podcastItem, It.IsAny<bool>()))
            .ReturnsAsync(new Cloudflare.Models.WriteResult(true, new Uri("https://s.cultpodcasts.com/abc")));
        _mocker.GetMock<ITweetPoster>()
            .Setup(x => x.PostTweet(podcastItem, It.IsAny<Uri?>(), It.IsAny<bool>()))
            .ReturnsAsync(new PostTweetResponse(TweetSendStatus.Sent));
        var sut = _mocker.CreateInstance<Tweeter>();

        // Act
        await sut.Tweet(youTubeRefreshed: true);

        // Assert
        _mocker.GetMock<ICataloguePlayableSocialPosts>().Verify(x => x.GetUntweeted(), Times.Once);
        _mocker.GetMock<ITweetPoster>()
            .Verify(x => x.PostTweet(olderFilm, It.IsAny<Uri?>(), It.IsAny<bool>()), Times.Never);
    }

    [Fact(DisplayName =
        "When a Bluesky run has room left after podcast episodes, then catalogue items are posted with their site links up to max-posts, because they share the run's budget.")]
    public async Task bluesky_run_posts_catalogue_items_within_max_posts()
    {
        // Arrange
        var podcast = _fixture.CreatePodcast();
        var podcastItem = new PodcastEpisode(podcast, _fixture.CreateStoredEpisode(podcast));
        var (organisation, report) = CreateNewsReport();
        var newsItem = CatalogueParentKindMapper.ToPostProjection(report, organisation);
        var filmItem = CatalogueParentKindMapper.ToPostProjection(CreateFilm());
        _mocker.GetMock<IPodcastEpisodeProvider>()
            .Setup(x => x.GetBlueskyReadyPodcastEpisodes(It.IsAny<bool>(),
                It.IsAny<IReadOnlyList<PodcastEpisode>?>()))
            .ReturnsAsync([podcastItem]);
        _mocker.GetMock<IShortnerService>()
            .Setup(x => x.Write(podcastItem, It.IsAny<bool>()))
            .ReturnsAsync(new Cloudflare.Models.WriteResult(true, new Uri("https://s.cultpodcasts.com/abc")));
        _mocker.GetMock<ICataloguePlayableSocialPosts>()
            .Setup(x => x.GetBlueskyReady())
            .ReturnsAsync([newsItem, filmItem]);
        _mocker.GetMock<IBlueskyPoster>()
            .Setup(x => x.Post(It.IsAny<PodcastEpisode>(), It.IsAny<Uri?>(), It.IsAny<bool>()))
            .ReturnsAsync(BlueskySendStatus.Success);
        var sut = _mocker.CreateInstance<BlueskyPostManager>();

        // Act
        await sut.Post(youTubeRefreshed: true);

        // Assert
        _mocker.GetMock<IBlueskyPoster>().Verify(x => x.Post(podcastItem, It.IsAny<Uri?>(), It.IsAny<bool>()), Times.Once);
        _mocker.GetMock<IBlueskyPoster>()
            .Verify(x => x.Post(newsItem, CataloguePlayableSiteLink.For(newsItem), false), Times.Once);
        _mocker.GetMock<IBlueskyPoster>().Verify(x => x.Post(filmItem, It.IsAny<Uri?>(), It.IsAny<bool>()), Times.Never);
        _mocker.GetMock<IShortnerService>()
            .Verify(x => x.Write(newsItem, It.IsAny<bool>()), Times.Never);
    }

    // ---- candidates and writer ---------------------------------------------------------------

    [Fact(DisplayName =
        "When catalogue tweet candidates are read, then only active, untweeted items with a postable link are returned newest first, because the podcast candidate rules apply to every kind.")]
    public async Task catalogue_untweeted_candidates_follow_the_podcast_rules()
    {
        // Arrange
        var (show, newest) = CreateTvEpisode();
        newest.SetRelease(CatalogueRelease.FromDateTimeUtc(DomainTestFixture.UtcDaysAgo(0).AddHours(1)));
        var tweeted = CreateTvEpisode().Episode;
        tweeted.OldTweeted = true;
        var ignored = CreateTvEpisode().Episode;
        ignored.Ignored = true;
        var noLink = CreateTvEpisode().Episode;
        noLink.Services = null;
        var (organisation, report) = CreateNewsReport();
        var film = CreateFilm();
        _mocker.GetMock<ITvShowRepository>()
            .Setup(x => x.GetAllBy(It.IsAny<Expression<Func<TvShow, bool>>>()))
            .Returns(() => new[] { show }.ToAsyncEnumerable());
        _mocker.GetMock<ITvShowEpisodeRepository>()
            .Setup(x => x.GetByTvShowId(show.Id, It.IsAny<Expression<Func<TvShowEpisode, bool>>>()))
            .Returns(() => new[] { tweeted, ignored, noLink, newest }.ToAsyncEnumerable());
        _mocker.GetMock<INewsOrganisationRepository>()
            .Setup(x => x.GetAllBy(It.IsAny<Expression<Func<NewsOrganisation, bool>>>()))
            .Returns(() => new[] { organisation }.ToAsyncEnumerable());
        _mocker.GetMock<INewsReportRepository>()
            .Setup(x => x.GetByNewsOrganisationId(organisation.Id, It.IsAny<Expression<Func<NewsReport, bool>>>()))
            .Returns(() => new[] { report }.ToAsyncEnumerable());
        _mocker.GetMock<IFilmRepository>()
            .Setup(x => x.GetAllBy(It.IsAny<Expression<Func<Film, bool>>>()))
            .Returns(() => new[] { film }.ToAsyncEnumerable());
        var sut = _mocker.CreateInstance<CataloguePlayableSocialPosts>();

        // Act
        var result = await sut.GetUntweeted();

        // Assert
        result.Select(x => x.Episode.Id).Should().Equal(newest.Id, report.Id, film.Id);
        result.Select(x => x.ContentKind).Should().Equal("TvShowEpisode", "NewsReport", "Film");
    }

    [Fact(DisplayName =
        "When a YouTube-authority news report is inside its parent's positive YouTube publishing delay, then it is still tweet-ready, because a positive delay means the audio was released before YouTube and there is nothing to wait for (#1375).")]
    public async Task positive_delay_youtube_authority_news_report_is_tweet_ready()
    {
        // Arrange
        var delay = TimeSpan.FromDays(1);
        var (organisation, report) = CreateYouTubeNewsReportWithPublishingOffset(delay.Ticks);
        SetupNewsReportOnlyCatalogue(organisation, report);
        var sut = _mocker.CreateInstance<CataloguePlayableSocialPosts>();

        // Act
        var result = await sut.GetUntweeted();

        // Assert
        result.Should().ContainSingle();
        result[0].Episode.Id.Should().Be(report.Id);
    }

    [Fact(DisplayName =
        "When a YouTube news report has a zero YouTube publishing delay, then it is tweet-ready as a NewsReport, because with no delay there is nothing for IsDelayedYouTubePublishing to hold back and the URL, window and projection checks all pass.")]
    public async Task zero_youtube_delay_news_report_is_tweet_ready()
    {
        // Arrange
        var (organisation, report) = CreateYouTubeNewsReportWithPublishingOffset(0);
        SetupNewsReportOnlyCatalogue(organisation, report);
        var sut = _mocker.CreateInstance<CataloguePlayableSocialPosts>();

        // Act
        var result = await sut.GetUntweeted();

        // Assert
        result.Should().ContainSingle();
        result[0].Episode.Id.Should().Be(report.Id);
        result[0].ContentKind.Should().Be("NewsReport");
    }

    [Fact(DisplayName =
        "When a YouTube-authority news report is inside its parent's positive YouTube publishing delay, then it is still Bluesky-ready, because GetBlueskyReady shares FilterReady and IsDelayedYouTubePublishing with GetUntweeted (#1375).")]
    public async Task positive_delay_youtube_authority_news_report_is_bluesky_ready()
    {
        // Arrange
        var delay = TimeSpan.FromDays(1);
        var (organisation, report) = CreateYouTubeNewsReportWithPublishingOffset(delay.Ticks);
        SetupNewsReportOnlyCatalogue(organisation, report);
        var sut = _mocker.CreateInstance<CataloguePlayableSocialPosts>();

        // Act
        var result = await sut.GetBlueskyReady();

        // Assert
        result.Should().ContainSingle();
        result[0].Episode.Id.Should().Be(report.Id);
    }

    [Fact(DisplayName =
        "When a YouTube news report has a zero YouTube publishing delay, then it is Bluesky-ready as a NewsReport, because GetBlueskyReady wires the same delay filter as GetUntweeted.")]
    public async Task zero_youtube_delay_news_report_is_bluesky_ready()
    {
        // Arrange
        var (organisation, report) = CreateYouTubeNewsReportWithPublishingOffset(0);
        SetupNewsReportOnlyCatalogue(organisation, report);
        var sut = _mocker.CreateInstance<CataloguePlayableSocialPosts>();

        // Act
        var result = await sut.GetBlueskyReady();

        // Assert
        result.Should().ContainSingle();
        result[0].Episode.Id.Should().Be(report.Id);
        result[0].ContentKind.Should().Be("NewsReport");
    }

    [Fact(DisplayName =
        "When the podcast filter returns an episode id that was not among catalogue candidates, then GetUntweeted fails, because ContentKind cannot be restored and Update requires it.")]
    public async Task filter_ready_throws_when_content_kind_cannot_be_restored()
    {
        // Arrange
        var (organisation, report) = CreateYouTubeNewsReportWithPublishingOffset(0);
        SetupNewsReportOnlyCatalogue(organisation, report);
        var unknownEpisodeId = _fixture.CreateGuid();
        _mocker.GetMock<IPodcastEpisodeFilter>()
            .Setup(x => x.GetMostRecentUntweetedCataloguePlayables(
                It.IsAny<PodcastBase>(), It.IsAny<IEnumerable<Episode>>(), It.IsAny<int>()))
            .ReturnsAsync((PodcastBase podcast, IEnumerable<Episode> _, int _) =>
                [new PodcastEpisode(podcast, new Episode { Id = unknownEpisodeId })]);
        var sut = _mocker.CreateInstance<CataloguePlayableSocialPosts>();

        // Act
        var act = async () => await sut.GetUntweeted();

        // Assert
        await act.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage($"*{unknownEpisodeId}*");
    }

    [Fact(DisplayName =
        "When a TV episode is marked tweeted, then the stored TV episode is reloaded by show and id and saved with tweeted set, because the writer must update the TV episode document.")]
    public async Task mark_tweeted_saves_the_tv_episode()
    {
        // Arrange
        var (show, tvEpisode) = CreateTvEpisode();
        var item = CatalogueParentKindMapper.ToPostProjection(tvEpisode, show);
        TvShowEpisode? saved = null;
        _mocker.GetMock<ITvShowEpisodeRepository>()
            .Setup(x => x.GetTvShowEpisode(show.Id, tvEpisode.Id))
            .ReturnsAsync(tvEpisode);
        _mocker.GetMock<ITvShowEpisodeRepository>()
            .Setup(x => x.Save(It.IsAny<TvShowEpisode>()))
            .Callback<TvShowEpisode>(x => saved = x)
            .Returns(Task.CompletedTask);
        var sut = _mocker.CreateInstance<CataloguePlayableSocialPosts>();

        // Act
        await sut.MarkTweeted(item, null);

        // Assert
        saved.Should().BeSameAs(tvEpisode);
        saved!.Tweeted.Should().BeTrue();
    }

    [Fact(DisplayName =
        "When a news report is marked posted to Bluesky, then the stored report is saved with the AT URI, because a later delete needs that URI.")]
    public async Task mark_bluesky_posted_saves_the_news_report()
    {
        // Arrange
        const string atUri = "at://did:plc:synthetic/app.bsky.feed.post/news";
        var (organisation, report) = CreateNewsReport();
        var item = CatalogueParentKindMapper.ToPostProjection(report, organisation);
        NewsReport? saved = null;
        _mocker.GetMock<INewsReportRepository>()
            .Setup(x => x.GetNewsReport(organisation.Id, report.Id))
            .ReturnsAsync(report);
        _mocker.GetMock<INewsReportRepository>()
            .Setup(x => x.Save(It.IsAny<NewsReport>()))
            .Callback<NewsReport>(x => saved = x)
            .Returns(Task.CompletedTask);
        var sut = _mocker.CreateInstance<CataloguePlayableSocialPosts>();

        // Act
        await sut.MarkBlueskyPosted(item, atUri);

        // Assert
        saved.Should().BeSameAs(report);
        saved!.BlueskyPost.Should().Be(atUri);
    }

    [Fact(DisplayName =
        "When clear-ignored-and-removed runs on a film, then the stored film is saved with ignored and removed false, because curator publish unblocks the same flags as podcast-episode Save.")]
    public async Task clear_ignored_and_removed_saves_the_film()
    {
        // Arrange
        var film = CreateFilm();
        film.Ignored = true;
        film.Removed = true;
        var item = CatalogueParentKindMapper.ToPostProjection(film);
        Film? saved = null;
        _mocker.GetMock<IFilmRepository>()
            .Setup(x => x.Update(film.Id, It.IsAny<Func<Film, bool>>()))
            .Returns<Guid, Func<Film, bool>>((_, mutate) =>
            {
                mutate(film);
                saved = film;
                return Task.FromResult<Film?>(film);
            });
        var sut = _mocker.CreateInstance<CataloguePlayableSocialPosts>();

        // Act
        await sut.ClearIgnoredAndRemoved(item);

        // Assert
        saved.Should().BeSameAs(film);
        saved!.Ignored.Should().BeFalse();
        saved.Removed.Should().BeFalse();
    }

    [Fact(DisplayName =
        "When a film is marked tweeted, then the stored film is saved with tweeted set, because the film document owns its post state.")]
    public async Task mark_tweeted_saves_the_film()
    {
        // Arrange
        var film = CreateFilm();
        var item = CatalogueParentKindMapper.ToPostProjection(film);
        Film? saved = null;
        _mocker.GetMock<IFilmRepository>()
            .Setup(x => x.Update(film.Id, It.IsAny<Func<Film, bool>>()))
            .Returns<Guid, Func<Film, bool>>((_, mutate) =>
            {
                mutate(film);
                saved = film;
                return Task.FromResult<Film?>(film);
            });
        var sut = _mocker.CreateInstance<CataloguePlayableSocialPosts>();

        // Act
        await sut.MarkTweeted(item, null);

        // Assert
        saved.Should().BeSameAs(film);
        saved!.Tweeted.Should().BeTrue();
        _mocker.GetMock<IFilmRepository>().Verify(x => x.Save(It.IsAny<Film>()), Times.Never);
    }

    [Fact(DisplayName =
        "When a film is marked tweeted while a trailer is attached, then the saved film is tweeted and still has that trailer, because the flag is written onto a re-read film and the trailer's episode row is already deleted.")]
    public async Task mark_tweeted_keeps_a_trailer_attached_concurrently()
    {
        // Arrange
        var film = CreateFilm();
        var trailer = new FilmTrailer
        {
            Id = _fixture.CreateGuid(),
            Title = _fixture.CreateTitle(),
            Url = new Uri($"https://www.youtube.com/watch?v={_fixture.CreateYouTubeId()}"),
            Length = _fixture.CreateDuration()
        };
        var item = CatalogueParentKindMapper.ToPostProjection(film);
        var stored = CopyFilm(film);
        var etag = "first";
        Film? saved = null;
        _mocker.GetMock<IFilmRepository>()
            .Setup(x => x.Update(film.Id, It.IsAny<Func<Film, bool>>()))
            .Returns<Guid, Func<Film, bool>>((id, mutate) => FilmDocumentUpdate.Apply(
                id,
                mutate,
                _ => Task.FromResult<FilmVersion?>(new FilmVersion(CopyFilm(stored), etag)),
                (candidate, match) =>
                {
                    if (match != etag)
                    {
                        return Task.FromResult(false);
                    }

                    if (stored.Trailers is not { Count: > 0 })
                    {
                        stored = CopyFilm(stored);
                        stored.Trailers = [trailer];
                        etag = "attached";
                        return Task.FromResult(false);
                    }

                    stored = candidate;
                    saved = candidate;
                    etag = "saved";
                    return Task.FromResult(true);
                }));
        var sut = _mocker.CreateInstance<CataloguePlayableSocialPosts>();

        // Act
        await sut.MarkTweeted(item, null);

        // Assert
        saved.Should().NotBeNull();
        saved!.Tweeted.Should().BeTrue();
        saved.Trailers.Should().ContainSingle().Which.Id.Should().Be(trailer.Id);
        _mocker.GetMock<IFilmRepository>().Verify(x => x.Save(It.IsAny<Film>()), Times.Never);
    }

    // ---- news show reports (#1616 slice 4) -----------------------------------------------------

    [Fact(DisplayName =
        "When a show's report is a tweet candidate, then it is projected under the show once, with the show's handles and the nested /news/{outlet}/{show}/{id} link, because #1616 posts a show report as the show's and not as the desk organisation's, and #1652 nests it under its outlet even after the candidate filter rewraps the pair, even when both the organisation and the show were released recently.")]
    public async Task show_report_candidate_is_projected_under_the_show_once()
    {
        // Arrange
        var (organisation, show, report) = CreateShowNewsReport();
        SetupShowReportCatalogue(organisation, show, report, organisationIsRecent: true, showIsRecent: true);
        var sut = _mocker.CreateInstance<CataloguePlayableSocialPosts>();

        // Act
        var result = await sut.GetUntweeted();

        // Assert
        var item = result.Should().ContainSingle().Subject;
        item.ContentKind.Should().Be("NewsReport");
        item.Podcast.Id.Should().Be(show.Id);
        item.Podcast.Name.Should().Be(show.Name);
        item.Podcast.TwitterHandle.Should().Be(show.TwitterHandle);
        item.Podcast.BlueskyHandle.Should().Be(show.BlueskyHandle);
        CataloguePlayableSiteLink.For(item).AbsolutePath
            .Should().StartWith(
                "/news/" + Uri.EscapeDataString(organisation.Name) + "/" + Uri.EscapeDataString(show.Name) + "/");
    }

    [Fact(DisplayName =
        "When a show's report is a Bluesky candidate, then it is projected under the show, because the Bluesky run reads the same candidates as the tweet run.")]
    public async Task show_report_candidate_is_projected_under_the_show_for_bluesky()
    {
        // Arrange
        var (organisation, show, report) = CreateShowNewsReport();
        SetupShowReportCatalogue(organisation, show, report, organisationIsRecent: true, showIsRecent: true);
        var sut = _mocker.CreateInstance<CataloguePlayableSocialPosts>();

        // Act
        var result = await sut.GetBlueskyReady();

        // Assert
        var item = result.Should().ContainSingle().Subject;
        item.Podcast.Id.Should().Be(show.Id);
        item.Podcast.BlueskyHandle.Should().Be(show.BlueskyHandle);
    }

    [Fact(DisplayName =
        "When the show was released since the cut-off but its organisation's latest release is older, then the show's report is still a candidate under the show, because the show's index pass raises only the show's latestReleased.")]
    public async Task show_released_more_recently_than_its_organisation_still_yields_the_report()
    {
        // Arrange
        var (organisation, show, report) = CreateShowNewsReport();
        SetupShowReportCatalogue(organisation, show, report, organisationIsRecent: false, showIsRecent: true);
        var sut = _mocker.CreateInstance<CataloguePlayableSocialPosts>();

        // Act
        var result = await sut.GetUntweeted();

        // Assert
        var item = result.Should().ContainSingle().Subject;
        item.Episode.Id.Should().Be(report.Id);
        item.Podcast.Id.Should().Be(show.Id);
    }

    [Fact(DisplayName =
        "When only the organisation was released since the cut-off, then its show's report is projected under the show read by id and a desk report stays under the organisation, because each report is posted as its own parent.")]
    public async Task organisation_reports_split_between_the_show_and_the_desk()
    {
        // Arrange
        var (organisation, show, report) = CreateShowNewsReport();
        var (_, deskReport) = CreateNewsReport();
        deskReport.SetNewsOrganisationProperties(organisation);
        SetupShowReportCatalogue(organisation, show, report, organisationIsRecent: true, showIsRecent: false);
        _mocker.GetMock<INewsReportRepository>()
            .Setup(x => x.GetByNewsOrganisationId(organisation.Id, It.IsAny<Expression<Func<NewsReport, bool>>>()))
            .Returns(() => new[] { report, deskReport }.ToAsyncEnumerable());
        var sut = _mocker.CreateInstance<CataloguePlayableSocialPosts>();

        // Act
        var result = await sut.GetUntweeted();

        // Assert
        result.Should().HaveCount(2);
        result.Single(x => x.Episode.Id == report.Id).Podcast.Id.Should().Be(show.Id);
        result.Single(x => x.Episode.Id == deskReport.Id).Podcast.Id.Should().Be(organisation.Id);
    }

    [Fact(DisplayName =
        "When a report's show is removed, then it is not a candidate while the organisation's desk report still is, because a removed show removes its reports and nothing else.")]
    public async Task removed_show_report_is_not_a_candidate()
    {
        // Arrange
        var (organisation, show, report) = CreateShowNewsReport();
        var (_, deskReport) = CreateNewsReport();
        deskReport.SetNewsOrganisationProperties(organisation);
        show.Removed = true;
        SetupShowReportCatalogue(organisation, show, report, organisationIsRecent: true, showIsRecent: false);
        _mocker.GetMock<INewsReportRepository>()
            .Setup(x => x.GetByNewsOrganisationId(organisation.Id, It.IsAny<Expression<Func<NewsReport, bool>>>()))
            .Returns(() => new[] { report, deskReport }.ToAsyncEnumerable());
        var sut = _mocker.CreateInstance<CataloguePlayableSocialPosts>();

        // Act
        var result = await sut.GetUntweeted();

        // Assert
        result.Select(x => x.Episode.Id).Should().Equal(deskReport.Id);
    }

    [Fact(DisplayName =
        "When a recently released show's organisation is removed, then none of its reports are candidates and the organisation's reports are not read, because a removed organisation removes its shows' reports.")]
    public async Task removed_organisation_of_a_recent_show_yields_nothing()
    {
        // Arrange
        var (organisation, show, report) = CreateShowNewsReport();
        organisation.Removed = true;
        SetupShowReportCatalogue(organisation, show, report, organisationIsRecent: false, showIsRecent: true);
        var sut = _mocker.CreateInstance<CataloguePlayableSocialPosts>();

        // Act
        var result = await sut.GetUntweeted();

        // Assert
        result.Should().BeEmpty();
        _mocker.GetMock<INewsReportRepository>().Verify(
            x => x.GetByNewsOrganisationId(organisation.Id, It.IsAny<Expression<Func<NewsReport, bool>>>()),
            Times.Never);
    }

    [Fact(DisplayName =
        "When a show's report is marked tweeted, then the report is found through the show's organisation and saved with the tweet id, because the projection's parent id is the show id and the report lives in its organisation's partition.")]
    public async Task mark_tweeted_saves_a_show_report_through_the_shows_organisation()
    {
        // Arrange
        var tweetId = _fixture.Create<string>();
        var (organisation, show, report) = CreateShowNewsReport();
        var item = CatalogueParentKindMapper.ToPostProjection(report, show);
        NewsReport? saved = null;
        _mocker.GetMock<INewsShowRepository>()
            .Setup(x => x.GetNewsShow(show.Id))
            .ReturnsAsync(show);
        _mocker.GetMock<INewsReportRepository>()
            .Setup(x => x.GetNewsReport(organisation.Id, report.Id))
            .ReturnsAsync(report);
        _mocker.GetMock<INewsReportRepository>()
            .Setup(x => x.Save(It.IsAny<NewsReport>()))
            .Callback<NewsReport>(x => saved = x)
            .Returns(Task.CompletedTask);
        var sut = _mocker.CreateInstance<CataloguePlayableSocialPosts>();

        // Act
        await sut.MarkTweeted(item, tweetId);

        // Assert
        saved.Should().BeSameAs(report);
        saved!.TweetPost.Should().Be(tweetId);
    }

    [Fact(DisplayName =
        "When a show's report is marked posted to Bluesky and the show row is gone, then the report is found by id and saved with the AT URI, because the post is already live and a miss would repost on the next run.")]
    public async Task mark_bluesky_posted_saves_a_show_report_when_the_show_row_is_missing()
    {
        // Arrange
        var atUri = "at://did:plc:" + _fixture.Create<string>();
        var (_, show, report) = CreateShowNewsReport();
        var item = CatalogueParentKindMapper.ToPostProjection(report, show);
        NewsReport? saved = null;
        _mocker.GetMock<INewsReportRepository>()
            .Setup(x => x.GetBy(It.IsAny<Expression<Func<NewsReport, bool>>>()))
            .ReturnsAsync(report);
        _mocker.GetMock<INewsReportRepository>()
            .Setup(x => x.Save(It.IsAny<NewsReport>()))
            .Callback<NewsReport>(x => saved = x)
            .Returns(Task.CompletedTask);
        var sut = _mocker.CreateInstance<CataloguePlayableSocialPosts>();

        // Act
        await sut.MarkBlueskyPosted(item, atUri);

        // Assert
        saved.Should().BeSameAs(report);
        saved!.BlueskyPost.Should().Be(atUri);
    }

    [Fact(DisplayName =
        "When ignored and removed are cleared on a show's report, then the report is found through the show and saved with both false, because curator publish unblocks a show report the same way as any other.")]
    public async Task clear_ignored_and_removed_saves_a_show_report()
    {
        // Arrange
        var (organisation, show, report) = CreateShowNewsReport();
        report.Ignored = true;
        report.Removed = true;
        var item = CatalogueParentKindMapper.ToPostProjection(report, show);
        NewsReport? saved = null;
        _mocker.GetMock<INewsShowRepository>()
            .Setup(x => x.GetNewsShow(show.Id))
            .ReturnsAsync(show);
        _mocker.GetMock<INewsReportRepository>()
            .Setup(x => x.GetNewsReport(organisation.Id, report.Id))
            .ReturnsAsync(report);
        _mocker.GetMock<INewsReportRepository>()
            .Setup(x => x.Save(It.IsAny<NewsReport>()))
            .Callback<NewsReport>(x => saved = x)
            .Returns(Task.CompletedTask);
        var sut = _mocker.CreateInstance<CataloguePlayableSocialPosts>();

        // Act
        await sut.ClearIgnoredAndRemoved(item);

        // Assert
        saved.Should().BeSameAs(report);
        saved!.Ignored.Should().BeFalse();
        saved.Removed.Should().BeFalse();
    }

    [Fact(DisplayName =
        "When a desk report is marked tweeted, then it is read from its organisation's partition and no show or id-only lookup is made, because the fallback is only for a projection whose parent is a show.")]
    public async Task mark_tweeted_on_a_desk_report_does_not_look_up_a_show()
    {
        // Arrange
        var (organisation, report) = CreateNewsReport();
        var item = CatalogueParentKindMapper.ToPostProjection(report, organisation);
        _mocker.GetMock<INewsReportRepository>()
            .Setup(x => x.GetNewsReport(organisation.Id, report.Id))
            .ReturnsAsync(report);
        var sut = _mocker.CreateInstance<CataloguePlayableSocialPosts>();

        // Act
        await sut.MarkTweeted(item, null);

        // Assert
        report.Tweeted.Should().BeTrue();
        _mocker.GetMock<INewsShowRepository>().Verify(x => x.GetNewsShow(It.IsAny<Guid>()), Times.Never);
        _mocker.GetMock<INewsReportRepository>()
            .Verify(x => x.GetBy(It.IsAny<Expression<Func<NewsReport, bool>>>()), Times.Never);
    }

    private static Film CopyFilm(Film source)
    {
        var copy = new Film(source.Name) { Id = source.Id, OldTweeted = source.OldTweeted, TweetPost = source.TweetPost };
        if (source.Trailers is not null)
        {
            copy.Trailers = source.Trailers.Select(trailer => new FilmTrailer
            {
                Id = trailer.Id,
                Title = trailer.Title,
                Url = trailer.Url,
                Length = trailer.Length
            }).ToList();
        }

        return copy;
    }

    [Fact(DisplayName =
        "When the catalogue writer is given a podcast episode, then it throws, because podcast episodes are saved through the episode repository.")]
    public async Task writer_rejects_podcast_episodes()
    {
        // Arrange
        var podcast = _fixture.CreatePodcast();
        var item = new PodcastEpisode(podcast, _fixture.CreateStoredEpisode(podcast));
        var sut = _mocker.CreateInstance<CataloguePlayableSocialPosts>();

        // Act
        var act = () => sut.MarkTweeted(item, null);

        // Assert
        await act.Should().ThrowAsync<ArgumentException>();
    }

    [Fact(DisplayName =
        "When a TV episode tweet is sent, then the new tweet id is passed to the catalogue writer, so un-tweet can delete by id (#1058).")]
    public async Task tv_tweet_passes_the_tweet_id()
    {
        // Arrange
        const string tweetId = "1850000000000000101";
        var (show, tvEpisode) = CreateTvEpisode();
        var item = CatalogueParentKindMapper.ToPostProjection(tvEpisode, show);
        _mocker.GetMock<ITweetBuilder>()
            .Setup(x => x.BuildTweet(item, It.IsAny<Uri?>(), It.IsAny<bool>()))
            .ReturnsAsync("tweet");
        _mocker.GetMock<ITwitterClient>()
            .Setup(x => x.Send("tweet", It.IsAny<CancellationToken>()))
            .ReturnsAsync(new PostTweetResponse(TweetSendStatus.Sent, TweetId: tweetId));
        var sut = _mocker.CreateInstance<TweetPoster>();

        // Act
        await sut.PostTweet(item, CataloguePlayableSiteLink.For(item));

        // Assert
        _mocker.GetMock<ICataloguePlayableSocialPosts>().Verify(x => x.MarkTweeted(item, tweetId), Times.Once);
    }

    [Fact(DisplayName =
        "When a TV episode is marked tweeted with an id, then the stored episode is saved with the flag and the id (#1058).")]
    public async Task mark_tweeted_stores_the_tweet_id()
    {
        // Arrange
        const string tweetId = "1850000000000000102";
        var (show, tvEpisode) = CreateTvEpisode();
        var item = CatalogueParentKindMapper.ToPostProjection(tvEpisode, show);
        TvShowEpisode? saved = null;
        _mocker.GetMock<ITvShowEpisodeRepository>()
            .Setup(x => x.GetTvShowEpisode(show.Id, tvEpisode.Id))
            .ReturnsAsync(tvEpisode);
        _mocker.GetMock<ITvShowEpisodeRepository>()
            .Setup(x => x.Save(It.IsAny<TvShowEpisode>()))
            .Callback<TvShowEpisode>(x => saved = x)
            .Returns(Task.CompletedTask);
        var sut = _mocker.CreateInstance<CataloguePlayableSocialPosts>();

        // Act
        await sut.MarkTweeted(item, tweetId);

        // Assert
        saved.Should().BeSameAs(tvEpisode);
        saved!.Tweeted.Should().BeTrue();
        saved.TweetPost.Should().Be(tweetId);
    }

    [Fact(DisplayName =
        "When a TV episode is marked tweeted without an id (duplicate refusal), then a stored id is kept.")]
    public async Task mark_tweeted_without_id_keeps_the_stored_id()
    {
        // Arrange
        const string tweetId = "1850000000000000103";
        var (show, tvEpisode) = CreateTvEpisode();
        tvEpisode.TweetPost = tweetId;
        var item = CatalogueParentKindMapper.ToPostProjection(tvEpisode, show);
        _mocker.GetMock<ITvShowEpisodeRepository>()
            .Setup(x => x.GetTvShowEpisode(show.Id, tvEpisode.Id))
            .ReturnsAsync(tvEpisode);
        var sut = _mocker.CreateInstance<CataloguePlayableSocialPosts>();

        // Act
        await sut.MarkTweeted(item, null);

        // Assert
        tvEpisode.Tweeted.Should().BeTrue();
        tvEpisode.TweetPost.Should().Be(tweetId);
    }

    [Fact(DisplayName =
        "The post projection of a film or TV episode carries the stored tweet id, so un-tweet of a catalogue item deletes by id.")]
    public void projection_carries_the_tweet_id()
    {
        // Arrange
        var film = CreateFilm();
        film.TweetPost = "1850000000000000104";
        var (show, tvEpisode) = CreateTvEpisode();
        tvEpisode.TweetPost = "1850000000000000105";

        // Act
        var filmItem = CatalogueParentKindMapper.ToPostProjection(film);
        var tvItem = CatalogueParentKindMapper.ToPostProjection(tvEpisode, show);

        // Assert
        filmItem.Episode.TweetPost.Should().Be(film.TweetPost);
        tvItem.Episode.TweetPost.Should().Be(tvEpisode.TweetPost);
    }

    // ---- #1674: streaming-only TV episodes, news reports and films --------------------------

    private static readonly Uri MaxUrl = new("https://play.max.com/show/synthetic-streaming-only");
    private static readonly Uri DiscoveryPlusUrl = new("https://www.discoveryplus.com/show/synthetic-streaming-only");

    /// <summary>Leaves only HBO Max and Discovery+ links: no YouTube, Spotify or Apple, the shape of a streaming-only release.</summary>
    private static Dictionary<string, ServiceLink> StreamingOnlyServices() =>
        new()
        {
            ["hboMax"] = new() { Url = MaxUrl },
            ["discoveryPlus"] = new() { Url = DiscoveryPlusUrl }
        };

    private void SetupTvOnlyCatalogue(TvShow show, params TvShowEpisode[] episodes)
    {
        _mocker.GetMock<ITvShowRepository>()
            .Setup(x => x.GetAllBy(It.IsAny<Expression<Func<TvShow, bool>>>()))
            .Returns(() => new[] { show }.ToAsyncEnumerable());
        _mocker.GetMock<ITvShowEpisodeRepository>()
            .Setup(x => x.GetByTvShowId(show.Id, It.IsAny<Expression<Func<TvShowEpisode, bool>>>()))
            .Returns(() => episodes.ToAsyncEnumerable());
        _mocker.GetMock<INewsOrganisationRepository>()
            .Setup(x => x.GetAllBy(It.IsAny<Expression<Func<NewsOrganisation, bool>>>()))
            .Returns(() => Array.Empty<NewsOrganisation>().ToAsyncEnumerable());
        _mocker.GetMock<IFilmRepository>()
            .Setup(x => x.GetAllBy(It.IsAny<Expression<Func<Film, bool>>>()))
            .Returns(() => Array.Empty<Film>().ToAsyncEnumerable());
    }

    private void SetupFilmOnlyCatalogue(Film film)
    {
        _mocker.GetMock<ITvShowRepository>()
            .Setup(x => x.GetAllBy(It.IsAny<Expression<Func<TvShow, bool>>>()))
            .Returns(() => Array.Empty<TvShow>().ToAsyncEnumerable());
        _mocker.GetMock<INewsOrganisationRepository>()
            .Setup(x => x.GetAllBy(It.IsAny<Expression<Func<NewsOrganisation, bool>>>()))
            .Returns(() => Array.Empty<NewsOrganisation>().ToAsyncEnumerable());
        _mocker.GetMock<IFilmRepository>()
            .Setup(x => x.GetAllBy(It.IsAny<Expression<Func<Film, bool>>>()))
            .Returns(() => new[] { film }.ToAsyncEnumerable());
    }

    [Fact(DisplayName =
        "When a recent unposted TV episode has only streaming URLs (Max and Discovery+, no YouTube or Spotify), then GetUntweeted and GetBlueskyReady both select it, because catalogue playables are postable with any watch/listen URL (#1674).")]
    public async Task streaming_only_tv_episode_is_selected_for_tweet_and_bluesky()
    {
        // Arrange
        var (show, tvEpisode) = CreateTvEpisode();
        tvEpisode.Services = StreamingOnlyServices();
        SetupTvOnlyCatalogue(show, tvEpisode);
        var sut = _mocker.CreateInstance<CataloguePlayableSocialPosts>();

        // Act
        var tweet = await sut.GetUntweeted();
        var bluesky = await sut.GetBlueskyReady();

        // Assert
        tweet.Should().ContainSingle().Which.Episode.Id.Should().Be(tvEpisode.Id);
        tweet[0].ContentKind.Should().Be("TvShowEpisode");
        bluesky.Should().ContainSingle().Which.Episode.Id.Should().Be(tvEpisode.Id);
        bluesky[0].ContentKind.Should().Be("TvShowEpisode");
    }

    [Fact(DisplayName =
        "When a recent unposted news report has only streaming URLs (Max and Discovery+, no YouTube or Spotify), then GetUntweeted and GetBlueskyReady both select it, because catalogue playables are postable with any watch/listen URL (#1674).")]
    public async Task streaming_only_news_report_is_selected_for_tweet_and_bluesky()
    {
        // Arrange
        var (organisation, report) = CreateNewsReport();
        report.Services = StreamingOnlyServices();
        SetupNewsReportOnlyCatalogue(organisation, report);
        var sut = _mocker.CreateInstance<CataloguePlayableSocialPosts>();

        // Act
        var tweet = await sut.GetUntweeted();
        var bluesky = await sut.GetBlueskyReady();

        // Assert
        tweet.Should().ContainSingle().Which.Episode.Id.Should().Be(report.Id);
        tweet[0].ContentKind.Should().Be("NewsReport");
        bluesky.Should().ContainSingle().Which.Episode.Id.Should().Be(report.Id);
        bluesky[0].ContentKind.Should().Be("NewsReport");
    }

    [Fact(DisplayName =
        "When a recent unposted film has only streaming URLs (Max and Discovery+, no YouTube or Spotify), then GetUntweeted and GetBlueskyReady both select it, because a film is a catalogue playable (#1674).")]
    public async Task streaming_only_film_is_selected_for_tweet_and_bluesky()
    {
        // Arrange
        var film = CreateFilm();
        film.Services = StreamingOnlyServices();
        SetupFilmOnlyCatalogue(film);
        var sut = _mocker.CreateInstance<CataloguePlayableSocialPosts>();

        // Act
        var tweet = await sut.GetUntweeted();
        var bluesky = await sut.GetBlueskyReady();

        // Assert
        tweet.Should().ContainSingle().Which.Episode.Id.Should().Be(film.Id);
        tweet[0].ContentKind.Should().Be("Film");
        bluesky.Should().ContainSingle().Which.Episode.Id.Should().Be(film.Id);
        bluesky[0].ContentKind.Should().Be("Film");
    }

    [Fact(DisplayName =
        "When a streaming-only TV episode is removed, ignored, already tweeted, already posted to Bluesky or outside the days window, then it is not selected, because the existing holds still apply (#1674).")]
    public async Task streaming_only_tv_episode_keeps_every_hold()
    {
        // Arrange
        var (show, removed) = CreateTvEpisode();
        removed.Removed = true;
        var ignored = CreateTvEpisode().Episode;
        ignored.Ignored = true;
        var tweeted = CreateTvEpisode().Episode;
        tweeted.TweetPost = "1850000000000000201";
        var blueskyPosted = CreateTvEpisode().Episode;
        blueskyPosted.BlueskyPost = "at://did:plc:synthetic/app.bsky.feed.post/streaming";
        var stale = CreateTvEpisode().Episode;
        stale.SetRelease(CatalogueRelease.FromDateTimeUtc(DomainTestFixture.UtcDaysAgo(20)));
        var all = new[] { removed, ignored, tweeted, blueskyPosted, stale };
        foreach (var episode in all)
        {
            episode.Services = StreamingOnlyServices();
        }

        SetupTvOnlyCatalogue(show, all);
        var sut = _mocker.CreateInstance<CataloguePlayableSocialPosts>();

        // Act
        var tweet = await sut.GetUntweeted();
        var bluesky = await sut.GetBlueskyReady();

        // Assert
        tweet.Select(x => x.Episode.Id).Should().Equal(blueskyPosted.Id);
        bluesky.Select(x => x.Episode.Id).Should().Equal(tweeted.Id);
    }

    [Fact(DisplayName =
        "When a streaming-only TV episode is tweeted, then the post links the streaming service and ends with the /tv site link, because the preferred watch URL is not assumed to be YouTube or Spotify (#1674).")]
    public async Task streaming_only_tv_tweet_links_the_streaming_url_and_the_site()
    {
        // Arrange
        var (show, tvEpisode) = CreateTvEpisode();
        tvEpisode.Services = StreamingOnlyServices();
        var item = CatalogueParentKindMapper.ToPostProjection(tvEpisode, show);
        var siteLink = CataloguePlayableSiteLink.For(item);
        var sut = _mocker.CreateInstance<TweetBuilder>();

        // Act
        var tweet = await sut.BuildTweet(item, siteLink);

        // Assert
        var lines = Lines(tweet);
        lines[0].Should().Be($"\"{tvEpisode.Title}\"");
        tweet.Should().Contain(MaxUrl.ToString());
        lines[^1].Should().Be(siteLink.AbsoluteUri);
    }

    [Fact(DisplayName =
        "When a streaming-only news report is posted to Bluesky, then the card links the streaming service as Other and the text carries the /news site link, because the preferred watch URL is not assumed to be YouTube or Spotify (#1674).")]
    public async Task streaming_only_news_bluesky_post_cards_the_streaming_url()
    {
        // Arrange
        var (organisation, report) = CreateNewsReport();
        report.Services = StreamingOnlyServices();
        var item = CatalogueParentKindMapper.ToPostProjection(report, organisation);
        var siteLink = CataloguePlayableSiteLink.For(item);
        var sut = _mocker.CreateInstance<BlueskyEmbedCardPostFactory>();

        // Act
        var post = await sut.Create(item, siteLink);

        // Assert
        post.Url.Should().Be(MaxUrl);
        post.UrlService.Should().Be(Service.Other);
        Lines(post.Text).Should().Contain(siteLink.AbsoluteUri);
    }

    // ---- #1898: state carried by an attach keeps the hourly jobs off the target ------------------------

    private Episode CreatePostedSourceEpisode()
    {
        var podcast = _fixture.CreatePodcast();
        var source = _fixture.CreateStoredEpisodeWithYouTubeOnly(podcast);
        source.Posted = true;
        source.TweetPost = _fixture.CreateTitle();
        source.BlueskyPost = _fixture.CreateTitle();
        return source;
    }

    [Fact(DisplayName =
        "When a TV episode takes the state of an already tweeted and Bluesky-posted episode (#1898), then neither GetUntweeted nor GetBlueskyReady selects it, because the carried state stops the hourly jobs posting the same video again.")]
    public async Task tv_episode_with_carried_state_is_not_a_tweet_or_bluesky_candidate()
    {
        // Arrange
        var (show, tvEpisode) = CreateTvEpisode();
        PostStateCarry.Carry(CreatePostedSourceEpisode(), tvEpisode);
        SetupTvOnlyCatalogue(show, tvEpisode);
        var sut = _mocker.CreateInstance<CataloguePlayableSocialPosts>();

        // Act
        var tweet = await sut.GetUntweeted();
        var bluesky = await sut.GetBlueskyReady();

        // Assert
        tweet.Should().BeEmpty();
        bluesky.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "When a news report takes the state of an already tweeted and Bluesky-posted episode (#1898), then neither GetUntweeted nor GetBlueskyReady selects it, because the carried state stops the hourly jobs posting the same video again.")]
    public async Task news_report_with_carried_state_is_not_a_tweet_or_bluesky_candidate()
    {
        // Arrange
        var (organisation, report) = CreateNewsReport();
        PostStateCarry.Carry(CreatePostedSourceEpisode(), report);
        SetupNewsReportOnlyCatalogue(organisation, report);
        var sut = _mocker.CreateInstance<CataloguePlayableSocialPosts>();

        // Act
        var tweet = await sut.GetUntweeted();
        var bluesky = await sut.GetBlueskyReady();

        // Assert
        tweet.Should().BeEmpty();
        bluesky.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "When a film takes the state of an already tweeted and Bluesky-posted episode (#1898), then neither GetUntweeted nor GetBlueskyReady selects it, because the carried state stops the hourly jobs posting the same video again.")]
    public async Task film_with_carried_state_is_not_a_tweet_or_bluesky_candidate()
    {
        // Arrange
        var film = CreateFilm();
        PostStateCarry.Carry(CreatePostedSourceEpisode(), film);
        SetupFilmOnlyCatalogue(film);
        var sut = _mocker.CreateInstance<CataloguePlayableSocialPosts>();

        // Act
        var tweet = await sut.GetUntweeted();
        var bluesky = await sut.GetBlueskyReady();

        // Assert
        tweet.Should().BeEmpty();
        bluesky.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "When a film takes the state of an episode that was never posted (#1898), then it is still a tweet and Bluesky candidate inside the window, because nothing is carried when nothing was posted.")]
    public async Task film_taking_an_unposted_episode_stays_a_candidate()
    {
        // Arrange
        var film = CreateFilm();
        var unposted = _fixture.CreateStoredEpisodeWithYouTubeOnly(_fixture.CreatePodcast());
        PostStateCarry.Carry(unposted, film);
        SetupFilmOnlyCatalogue(film);
        var sut = _mocker.CreateInstance<CataloguePlayableSocialPosts>();

        // Act
        var tweet = await sut.GetUntweeted();
        var bluesky = await sut.GetBlueskyReady();

        // Assert
        tweet.Should().ContainSingle().Which.Episode.Id.Should().Be(film.Id);
        bluesky.Should().ContainSingle().Which.Episode.Id.Should().Be(film.Id);
    }
}
