using FluentAssertions;
using Microsoft.Extensions.Logging;
using Moq;
using Moq.AutoMock;
using RedditPodcastPoster.Episodes.Matching;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.PodcastServices.Abstractions;
using RedditPodcastPoster.PodcastServices.Spotify;
using RedditPodcastPoster.PodcastServices.Spotify.Client;
using RedditPodcastPoster.PodcastServices.Spotify.Finders;
using RedditPodcastPoster.PodcastServices.Spotify.Logging;
using RedditPodcastPoster.PodcastServices.Spotify.Models;
using RedditPodcastPoster.PodcastServices.Spotify.Paginators;
using RedditPodcastPoster.PodcastServices.Spotify.Providers;
using SpotifyAPI.Web;
using RedditPodcastPoster.PodcastServices.Abstractions.Models;

namespace RedditPodcastPoster.PodcastServices.Spotify.Tests.BusinessRules.Providers;

/// <summary>
/// Name-match episode fetch must use a normal Spotify page size and aggregate all unique episodes.
/// Limit=1 plus FirstOrDefault aggregation caused discovery curation hangs / truncated results.
/// </summary>
public class SpotifyPodcastEpisodesProviderRules
{
    private readonly DomainTestFixture _fixture = new();
    private readonly AutoMocker _mocker = new();

    [Fact(DisplayName =
        "When resolving by podcast name with ReleasedSince, GetShowEpisodes uses Limit=50 " +
        "because Limit=1 walks one HTTP call per episode and times out discovery curation.")]
    public async Task Name_path_uses_spotify_page_size_when_released_since_set()
    {
        // Arrange
        ShowEpisodesRequest? capturedRequest = null;
        var show = new SimpleShow { Id = "show-1", Name = "News Hour" };
        var episode = CreateEpisode("ep-1", daysAgo: 1);
        var wrapper = _mocker.GetMock<ISpotifyClientWrapper>();
        wrapper
            .Setup(x => x.GetSimpleShows(It.IsAny<SearchRequest>(), It.IsAny<IndexingContext>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([show]);
        wrapper
            .Setup(x => x.GetShowEpisodes(
                show.Id,
                It.IsAny<ShowEpisodesRequest>(),
                It.IsAny<IndexingContext>(),
                It.IsAny<CancellationToken>()))
            .Callback<string, ShowEpisodesRequest, IndexingContext, CancellationToken>((_, request, _, _) =>
                capturedRequest = request)
            .ReturnsAsync(new Paging<SimpleEpisode> { Items = [episode], Next = null });

        var finder = _mocker.GetMock<ISpotifySearchResultFinder>();
        finder
            .Setup(x => x.FindMatchingPodcasts(It.IsAny<string>(), It.IsAny<List<SimpleShow>?>()))
            .Returns([show]);

        var paginator = _mocker.GetMock<ISpotifyQueryPaginator>();
        paginator
            .Setup(x => x.PaginateEpisodes(It.IsAny<IPaginatable<SimpleEpisode>?>(), It.IsAny<IndexingContext>()))
            .ReturnsAsync(new PodcastEpisodesResult([episode]));

        var sut = _mocker.CreateInstance<SpotifyPodcastEpisodesProvider>();
        var request = new FindSpotifyEpisodeRequest(
            PodcastSpotifyId: "",
            PodcastName: "News Hour",
            EpisodeSpotifyId: "",
            EpisodeTitle: "Today",
            Released: DateTime.UtcNow.Date.AddDays(-1),
            HasExpensiveSpotifyEpisodesQuery: false);
        var indexingContext = new IndexingContext(
            ReleasedSince: DateTime.UtcNow.Date.AddDays(-2),
            SkipPodcastDiscovery: false);

        // Act
        await sut.GetAllEpisodes(request, indexingContext, Market.CountryCode);

        // Assert
        capturedRequest.Should().NotBeNull();
        capturedRequest!.Limit.Should().Be(50);
    }

    [Fact(DisplayName =
        "When name-path pagination returns multiple distinct episode ids, GetAllEpisodes returns all of them " +
        "because GroupBy.FirstOrDefault kept only the first id group and dropped the rest.")]
    public async Task Name_path_aggregates_all_unique_episodes_not_first_group_only()
    {
        // Arrange
        var show = new SimpleShow { Id = "show-1", Name = "News Hour" };
        var episode1 = CreateEpisode("ep-1", daysAgo: 1);
        var episode2 = CreateEpisode("ep-2", daysAgo: 0);
        var wrapper = _mocker.GetMock<ISpotifyClientWrapper>();
        wrapper
            .Setup(x => x.GetSimpleShows(It.IsAny<SearchRequest>(), It.IsAny<IndexingContext>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([show]);
        wrapper
            .Setup(x => x.GetShowEpisodes(
                show.Id,
                It.IsAny<ShowEpisodesRequest>(),
                It.IsAny<IndexingContext>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Paging<SimpleEpisode> { Items = [episode1, episode2], Next = null });

        var finder = _mocker.GetMock<ISpotifySearchResultFinder>();
        finder
            .Setup(x => x.FindMatchingPodcasts(It.IsAny<string>(), It.IsAny<List<SimpleShow>?>()))
            .Returns([show]);

        var paginator = _mocker.GetMock<ISpotifyQueryPaginator>();
        paginator
            .Setup(x => x.PaginateEpisodes(It.IsAny<IPaginatable<SimpleEpisode>?>(), It.IsAny<IndexingContext>()))
            .ReturnsAsync(new PodcastEpisodesResult([episode1, episode2]));

        var sut = _mocker.CreateInstance<SpotifyPodcastEpisodesProvider>();
        var request = new FindSpotifyEpisodeRequest(
            PodcastSpotifyId: "",
            PodcastName: "News Hour",
            EpisodeSpotifyId: "",
            EpisodeTitle: "Today",
            Released: DateTime.UtcNow.Date,
            HasExpensiveSpotifyEpisodesQuery: false);
        var indexingContext = new IndexingContext(
            ReleasedSince: DomainTestFixture.UtcDateDaysAgo(2),
            SkipPodcastDiscovery: false);

        // Act
        var result = await sut.GetAllEpisodes(request, indexingContext, Market.CountryCode);

        // Assert
        result.Episodes.Select(x => x.Id).Should().BeEquivalentTo(episode1.Id, episode2.Id);
    }

    [Fact(DisplayName =
        "When resolving by known Spotify show id with ReleasedSince, GetShowEpisodes uses Limit=5 " +
        "because the indexing known-id path page size must stay bounded without using Limit=1.")]
    public async Task Known_id_path_uses_limit_five_when_released_since_set()
    {
        // Arrange
        ShowEpisodesRequest? capturedRequest = null;
        var showId = _fixture.CreateSpotifyId();
        var episode = CreateEpisode(_fixture.CreateSpotifyId(), daysAgo: 1);
        var wrapper = _mocker.GetMock<ISpotifyClientWrapper>();
        wrapper
            .Setup(x => x.GetShowEpisodes(
                showId,
                It.IsAny<ShowEpisodesRequest>(),
                It.IsAny<IndexingContext>(),
                It.IsAny<CancellationToken>()))
            .Callback<string, ShowEpisodesRequest, IndexingContext, CancellationToken>((_, request, _, _) =>
                capturedRequest = request)
            .ReturnsAsync(new Paging<SimpleEpisode> { Items = [episode], Next = null });

        var paginator = _mocker.GetMock<ISpotifyQueryPaginator>();
        paginator
            .Setup(x => x.PaginateEpisodes(It.IsAny<IPaginatable<SimpleEpisode>?>(), It.IsAny<IndexingContext>()))
            .ReturnsAsync(new PodcastEpisodesResult([episode]));

        var sut = _mocker.CreateInstance<SpotifyPodcastEpisodesProvider>();
        var indexingContext = new IndexingContext(
            ReleasedSince: DomainTestFixture.UtcDateDaysAgo(2),
            SkipPodcastDiscovery: true);

        // Act
        await sut.GetEpisodes(
            new GetEpisodesRequest(new SpotifyPodcastId(showId), Market.CountryCode),
            indexingContext);

        // Assert
        capturedRequest.Should().NotBeNull();
        capturedRequest!.Limit.Should().Be(5);
        wrapper.Verify(
            x => x.GetSimpleShows(It.IsAny<SearchRequest>(), It.IsAny<IndexingContext>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact(DisplayName =
        "When SkipExpensiveSpotifyQueries is set with no ReleasedSince window and the podcast has an expensive Spotify query, " +
        "name-path GetAllEpisodes skips pagination because an unbounded walk of a high-volume catalogue by podcast name burns Spotify quota.")]
    public async Task Name_path_skips_pagination_when_expensive_query_guard_set()
    {
        // Arrange
        var show = new SimpleShow { Id = _fixture.CreateSpotifyId(), Name = _fixture.CreateTitle() };
        var episode = CreateEpisode(_fixture.CreateSpotifyId(), daysAgo: 1);
        var wrapper = _mocker.GetMock<ISpotifyClientWrapper>();
        wrapper
            .Setup(x => x.GetSimpleShows(It.IsAny<SearchRequest>(), It.IsAny<IndexingContext>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([show]);
        wrapper
            .Setup(x => x.GetShowEpisodes(
                show.Id,
                It.IsAny<ShowEpisodesRequest>(),
                It.IsAny<IndexingContext>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Paging<SimpleEpisode> { Items = [episode], Next = "https://api.spotify.com/v1/shows/x/episodes?offset=1" });

        var finder = _mocker.GetMock<ISpotifySearchResultFinder>();
        finder
            .Setup(x => x.FindMatchingPodcasts(It.IsAny<string>(), It.IsAny<List<SimpleShow>?>()))
            .Returns([show]);

        var paginator = _mocker.GetMock<ISpotifyQueryPaginator>();
        var sut = _mocker.CreateInstance<SpotifyPodcastEpisodesProvider>();
        var request = new FindSpotifyEpisodeRequest(
            PodcastSpotifyId: "",
            PodcastName: show.Name,
            EpisodeSpotifyId: "",
            EpisodeTitle: _fixture.CreateTitle(),
            Released: DomainTestFixture.UtcDateDaysAgo(1),
            HasExpensiveSpotifyEpisodesQuery: true);
        var indexingContext = new IndexingContext(
            SkipPodcastDiscovery: false,
            SkipExpensiveSpotifyQueries: true);

        // Act
        var result = await sut.GetAllEpisodes(request, indexingContext, Market.CountryCode);

        // Assert
        result.Episodes.Should().BeEmpty();
        paginator.Verify(
            x => x.PaginateEpisodes(It.IsAny<IPaginatable<SimpleEpisode>?>(), It.IsAny<IndexingContext>()),
            Times.Never);
    }

    [Fact(DisplayName =
        "When SkipExpensiveSpotifyQueries is set with a ReleasedSince window, name-path GetAllEpisodes still paginates " +
        "because ascending catalogues put the newest episodes last and skipping leaves only the oldest page.")]
    public async Task Name_path_paginates_expensive_query_when_released_since_set()
    {
        // Arrange
        var show = new SimpleShow { Id = _fixture.CreateSpotifyId(), Name = _fixture.CreateTitle() };
        var oldest = CreateEpisode(_fixture.CreateSpotifyId(), daysAgo: 2000);
        var recent = CreateEpisode(_fixture.CreateSpotifyId(), daysAgo: 1);
        var wrapper = _mocker.GetMock<ISpotifyClientWrapper>();
        wrapper
            .Setup(x => x.GetSimpleShows(It.IsAny<SearchRequest>(), It.IsAny<IndexingContext>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([show]);
        wrapper
            .Setup(x => x.GetShowEpisodes(
                show.Id,
                It.IsAny<ShowEpisodesRequest>(),
                It.IsAny<IndexingContext>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Paging<SimpleEpisode>
            {
                Items = [oldest],
                Next = "https://api.spotify.com/v1/shows/x/episodes?offset=1"
            });

        var finder = _mocker.GetMock<ISpotifySearchResultFinder>();
        finder
            .Setup(x => x.FindMatchingPodcasts(It.IsAny<string>(), It.IsAny<List<SimpleShow>?>()))
            .Returns([show]);

        var paginator = _mocker.GetMock<ISpotifyQueryPaginator>();
        paginator
            .Setup(x => x.PaginateEpisodes(It.IsAny<IPaginatable<SimpleEpisode>?>(), It.IsAny<IndexingContext>()))
            .ReturnsAsync(new PodcastEpisodesResult([oldest, recent]));

        var sut = _mocker.CreateInstance<SpotifyPodcastEpisodesProvider>();
        var request = new FindSpotifyEpisodeRequest(
            PodcastSpotifyId: "",
            PodcastName: show.Name,
            EpisodeSpotifyId: "",
            EpisodeTitle: _fixture.CreateTitle(),
            Released: DomainTestFixture.UtcDateDaysAgo(1),
            HasExpensiveSpotifyEpisodesQuery: true);
        var indexingContext = new IndexingContext(
            ReleasedSince: DomainTestFixture.UtcDateDaysAgo(2),
            SkipPodcastDiscovery: false,
            SkipExpensiveSpotifyQueries: true);

        // Act
        var result = await sut.GetAllEpisodes(request, indexingContext, Market.CountryCode);

        // Assert
        result.Episodes.Select(x => x.Id).Should().Contain(recent.Id);
        paginator.Verify(
            x => x.PaginateEpisodes(It.IsAny<IPaginatable<SimpleEpisode>?>(), It.IsAny<IndexingContext>()),
            Times.Once);
    }

    [Fact(DisplayName =
        "When SkipPodcastDiscovery is set and PodcastSpotifyId is empty, GetAllEpisodes does not name-search or fetch show episodes " +
        "because hourly indexing keeps discovery off and must never fall into MatchOtherServices-style show search.")]
    public async Task Empty_spotify_id_with_skip_podcast_discovery_does_not_name_search()
    {
        // Arrange
        var wrapper = _mocker.GetMock<ISpotifyClientWrapper>();
        var paginator = _mocker.GetMock<ISpotifyQueryPaginator>();
        var sut = _mocker.CreateInstance<SpotifyPodcastEpisodesProvider>();
        var request = new FindSpotifyEpisodeRequest(
            PodcastSpotifyId: "",
            PodcastName: _fixture.CreateTitle(),
            EpisodeSpotifyId: "",
            EpisodeTitle: _fixture.CreateTitle(),
            Released: DomainTestFixture.UtcDateDaysAgo(1),
            HasExpensiveSpotifyEpisodesQuery: true);
        var indexingContext = new IndexingContext(
            ReleasedSince: DomainTestFixture.UtcDateDaysAgo(7),
            SkipPodcastDiscovery: true,
            SkipExpensiveSpotifyQueries: true);

        // Act
        var result = await sut.GetAllEpisodes(request, indexingContext, Market.CountryCode);

        // Assert
        result.Episodes.Should().BeEmpty();
        wrapper.Verify(
            x => x.GetSimpleShows(It.IsAny<SearchRequest>(), It.IsAny<IndexingContext>(), It.IsAny<CancellationToken>()),
            Times.Never);
        wrapper.Verify(
            x => x.GetShowEpisodes(
                It.IsAny<string>(),
                It.IsAny<ShowEpisodesRequest>(),
                It.IsAny<IndexingContext>(),
                It.IsAny<CancellationToken>()),
            Times.Never);
        paginator.Verify(
            x => x.PaginateEpisodes(It.IsAny<IPaginatable<SimpleEpisode>?>(), It.IsAny<IndexingContext>()),
            Times.Never);
    }

    [Fact(DisplayName =
        "When SkipExpensiveSpotifyQueries is set with no ReleasedSince window and the known-id podcast has an expensive Spotify query, " +
        "GetEpisodes returns only the first page because an unbounded PaginateEpisodes over a high-volume catalogue burns Spotify quota.")]
    public async Task Known_id_path_returns_first_page_only_when_expensive_query_guard_set()
    {
        // Arrange
        var showId = _fixture.CreateSpotifyId();
        var episode = CreateEpisode(_fixture.CreateSpotifyId(), daysAgo: 1);
        var wrapper = _mocker.GetMock<ISpotifyClientWrapper>();
        wrapper
            .Setup(x => x.GetShowEpisodes(
                showId,
                It.IsAny<ShowEpisodesRequest>(),
                It.IsAny<IndexingContext>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Paging<SimpleEpisode>
            {
                Items = [episode],
                Next = "https://api.spotify.com/v1/shows/x/episodes?offset=5"
            });

        var paginator = _mocker.GetMock<ISpotifyQueryPaginator>();
        var sut = _mocker.CreateInstance<SpotifyPodcastEpisodesProvider>();
        var indexingContext = new IndexingContext(
            SkipPodcastDiscovery: true,
            SkipExpensiveSpotifyQueries: true);

        // Act
        var result = await sut.GetEpisodes(
            new GetEpisodesRequest(new SpotifyPodcastId(showId), Market.CountryCode, HasExpensiveSpotifyEpisodesQuery: true),
            indexingContext);

        // Assert
        result.Episodes.Select(x => x.Id).Should().ContainSingle().Which.Should().Be(episode.Id);
        paginator.Verify(
            x => x.PaginateEpisodes(It.IsAny<IPaginatable<SimpleEpisode>?>(), It.IsAny<IndexingContext>()),
            Times.Never);
    }

    [Fact(DisplayName =
        "When SkipExpensiveSpotifyQueries is set with a ReleasedSince window, known-id GetEpisodes still paginates " +
        "because an expensive ascending catalogue returns the oldest episodes first and the in-window row is never on page one.")]
    public async Task Known_id_path_paginates_expensive_query_when_released_since_set()
    {
        // Arrange
        var showId = _fixture.CreateSpotifyId();
        var oldest = CreateEpisode(_fixture.CreateSpotifyId(), daysAgo: 2000);
        var recent = CreateEpisode(_fixture.CreateSpotifyId(), daysAgo: 1);
        ShowEpisodesRequest? capturedRequest = null;
        var wrapper = _mocker.GetMock<ISpotifyClientWrapper>();
        wrapper
            .Setup(x => x.GetShowEpisodes(
                showId,
                It.IsAny<ShowEpisodesRequest>(),
                It.IsAny<IndexingContext>(),
                It.IsAny<CancellationToken>()))
            .Callback<string, ShowEpisodesRequest, IndexingContext, CancellationToken>((_, request, _, _) =>
                capturedRequest = request)
            .ReturnsAsync(new Paging<SimpleEpisode>
            {
                Items = [oldest],
                Next = "https://api.spotify.com/v1/shows/x/episodes?offset=5"
            });

        var paginator = _mocker.GetMock<ISpotifyQueryPaginator>();
        paginator
            .Setup(x => x.PaginateEpisodes(It.IsAny<IPaginatable<SimpleEpisode>?>(), It.IsAny<IndexingContext>()))
            .ReturnsAsync(new PodcastEpisodesResult([oldest, recent]));

        var sut = _mocker.CreateInstance<SpotifyPodcastEpisodesProvider>();
        var indexingContext = new IndexingContext(
            ReleasedSince: DomainTestFixture.UtcDateDaysAgo(2),
            SkipPodcastDiscovery: true,
            SkipExpensiveSpotifyQueries: true);

        // Act
        var result = await sut.GetEpisodes(
            new GetEpisodesRequest(new SpotifyPodcastId(showId), Market.CountryCode, HasExpensiveSpotifyEpisodesQuery: true),
            indexingContext);

        // Assert
        capturedRequest.Should().NotBeNull();
        capturedRequest!.Limit.Should().Be(50);
        result.Episodes.Select(x => x.Id).Should().Contain(recent.Id);
        paginator.Verify(
            x => x.PaginateEpisodes(
                It.IsAny<IPaginatable<SimpleEpisode>?>(),
                It.Is<IndexingContext>(ctx =>
                    ctx.ReleasedSince == EpisodeReleaseTolerance.GetSpotifyCatalogueFetchReleasedSince(
                        indexingContext.ReleasedSince))),
            Times.Once);
    }

    [Fact(DisplayName =
        "When GetEpisodes paginates with ReleasedSince, the Spotify fetch window is widened by the " +
        "audio-release consideration threshold so a date-only Spotify row one day before the indexing floor " +
        "remains a catalogue candidate for YouTube-discovered enrichment.")]
    public async Task Known_id_path_widens_released_since_for_spotify_catalogue_fetch()
    {
        // Arrange
        var showId = _fixture.CreateSpotifyId();
        var indexingReleasedSince = DomainTestFixture.UtcDateDaysAgo(2);
        var episodeJustBeforeFloor = CreateEpisode(_fixture.CreateSpotifyId(), daysAgo: 3);
        IndexingContext? capturedFetchContext = null;
        var wrapper = _mocker.GetMock<ISpotifyClientWrapper>();
        wrapper
            .Setup(x => x.GetShowEpisodes(
                showId,
                It.IsAny<ShowEpisodesRequest>(),
                It.IsAny<IndexingContext>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Paging<SimpleEpisode>
            {
                Items = [episodeJustBeforeFloor],
                Next = null
            });

        var paginator = _mocker.GetMock<ISpotifyQueryPaginator>();
        paginator
            .Setup(x => x.PaginateEpisodes(It.IsAny<IPaginatable<SimpleEpisode>?>(), It.IsAny<IndexingContext>()))
            .Callback<IPaginatable<SimpleEpisode>?, IndexingContext>((_, ctx) => capturedFetchContext = ctx)
            .ReturnsAsync(new PodcastEpisodesResult([episodeJustBeforeFloor]));

        var sut = _mocker.CreateInstance<SpotifyPodcastEpisodesProvider>();
        var indexingContext = new IndexingContext(
            ReleasedSince: indexingReleasedSince,
            SkipPodcastDiscovery: true,
            SkipExpensiveSpotifyQueries: false);

        // Act
        var result = await sut.GetEpisodes(
            new GetEpisodesRequest(new SpotifyPodcastId(showId), Market.CountryCode),
            indexingContext);

        // Assert
        capturedFetchContext.Should().NotBeNull();
        capturedFetchContext!.ReleasedSince.Should().Be(
            EpisodeReleaseTolerance.GetSpotifyCatalogueFetchReleasedSince(indexingReleasedSince));
        capturedFetchContext.ReleasedSince.Should().BeBefore(indexingReleasedSince.Date);
        result.Episodes.Select(x => x.Id).Should().Contain(episodeJustBeforeFloor.Id);
    }

    [Fact(DisplayName =
        "When the first page includes a non-playable episode, GetEpisodes excludes it under the expensive-query guard " +
        "because paywalled Spotify episodes must not enter the catalogue matching cache.")]
    public async Task Known_id_path_excludes_non_playable_on_first_page()
    {
        // Arrange
        var showId = _fixture.CreateSpotifyId();
        var free = CreateEpisode(_fixture.CreateSpotifyId(), daysAgo: 1, isPlayable: true);
        var paywalled = CreateEpisode(_fixture.CreateSpotifyId(), daysAgo: 1, isPlayable: false);
        var wrapper = _mocker.GetMock<ISpotifyClientWrapper>();
        wrapper
            .Setup(x => x.GetShowEpisodes(
                showId,
                It.IsAny<ShowEpisodesRequest>(),
                It.IsAny<IndexingContext>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Paging<SimpleEpisode>
            {
                Items = [free, paywalled],
                Next = "https://api.spotify.com/v1/shows/x/episodes?offset=5"
            });

        var sut = _mocker.CreateInstance<SpotifyPodcastEpisodesProvider>();
        var indexingContext = new IndexingContext(
            SkipPodcastDiscovery: true,
            SkipExpensiveSpotifyQueries: true);

        // Act
        var result = await sut.GetEpisodes(
            new GetEpisodesRequest(new SpotifyPodcastId(showId), Market.CountryCode, HasExpensiveSpotifyEpisodesQuery: true),
            indexingContext);

        // Assert
        result.Episodes.Select(x => x.Id).Should().ContainSingle().Which.Should().Be(free.Id);
    }

    [Fact(DisplayName =
        "When the show page lists a non-playable episode with restrictions.reason=market (an age-restricted episode seen without a user token), " +
        "GetEpisodes keeps it and logs a Warning that it was kept despite the market restriction, " +
        "because dropping it here stops the enricher's keep-market rule from ever being reached (#1795).")]
    public async Task Show_page_keeps_market_restricted_non_playable_episode_with_warning()
    {
        // Arrange
        var showId = _fixture.CreateSpotifyId();
        var free = CreateEpisode(_fixture.CreateSpotifyId(), daysAgo: 1, isPlayable: true);
        var ageRestricted = CreateRestrictedEpisode(_fixture.CreateSpotifyId(), "market");
        var logger = _mocker.GetMock<ILogger<SpotifyPodcastEpisodesProvider>>();
        StubShowPage(showId, [free, ageRestricted]);
        var sut = _mocker.CreateInstance<SpotifyPodcastEpisodesProvider>();

        // Act
        var result = await sut.GetEpisodes(
            new GetEpisodesRequest(new SpotifyPodcastId(showId), Market.CountryCode, HasExpensiveSpotifyEpisodesQuery: true),
            new IndexingContext(SkipPodcastDiscovery: true, SkipExpensiveSpotifyQueries: true));

        // Assert
        result.Episodes.Select(x => x.Id).Should().BeEquivalentTo([free.Id, ageRestricted.Id]);
        logger.Verify(
            x => x.Log(
                LogLevel.Warning,
                It.IsAny<EventId>(),
                It.Is<It.IsAnyType>((v, _) =>
                    v!.ToString()!.Contains(SpotifyNonPlayableSkipLogger.ReturnedDespiteMarketMessagePrefix) &&
                    v!.ToString()!.Contains(ageRestricted.Id)),
                It.IsAny<Exception>(),
                It.IsAny<Func<It.IsAnyType, Exception?, string>>()),
            Times.Once);
        logger.Verify(
            x => x.Log(
                LogLevel.Error,
                It.IsAny<EventId>(),
                It.IsAny<It.IsAnyType>(),
                It.IsAny<Exception>(),
                It.IsAny<Func<It.IsAnyType, Exception?, string>>()),
            Times.Never);
    }

    [Fact(DisplayName =
        "When the show page lists a non-playable episode with restrictions.reason=payment_required, or with no restrictions at all, " +
        "GetEpisodes still drops it, because only the market restriction is kept; paid or subscriber-only episodes must not enter the catalogue (#1795).")]
    public async Task Show_page_drops_payment_required_and_unrestricted_non_playable_episodes()
    {
        // Arrange
        var showId = _fixture.CreateSpotifyId();
        var free = CreateEpisode(_fixture.CreateSpotifyId(), daysAgo: 1, isPlayable: true);
        var paid = CreateRestrictedEpisode(_fixture.CreateSpotifyId(), "payment_required");
        var noReason = CreateEpisode(_fixture.CreateSpotifyId(), daysAgo: 1, isPlayable: false);
        StubShowPage(showId, [free, paid, noReason]);
        var sut = _mocker.CreateInstance<SpotifyPodcastEpisodesProvider>();

        // Act
        var result = await sut.GetEpisodes(
            new GetEpisodesRequest(new SpotifyPodcastId(showId), Market.CountryCode, HasExpensiveSpotifyEpisodesQuery: true),
            new IndexingContext(SkipPodcastDiscovery: true, SkipExpensiveSpotifyQueries: true));

        // Assert
        result.Episodes.Select(x => x.Id).Should().ContainSingle().Which.Should().Be(free.Id);
    }

    private void StubShowPage(string showId, IList<SimpleEpisode> items) =>
        _mocker.GetMock<ISpotifyClientWrapper>()
            .Setup(x => x.GetShowEpisodes(
                showId,
                It.IsAny<ShowEpisodesRequest>(),
                It.IsAny<IndexingContext>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Paging<SimpleEpisode>
            {
                Items = items.ToList(),
                Next = "https://api.spotify.com/v1/shows/x/episodes?offset=5"
            });

    private SimpleEpisode CreateRestrictedEpisode(string id, string reason) =>
        new SimpleEpisodeWithRestrictions
        {
            Id = id,
            Name = _fixture.CreateTitle(),
            ReleaseDate = DomainTestFixture.UtcDateDaysAgo(1).ToString("yyyy-MM-dd"),
            Type = ItemType.Episode,
            IsPlayable = false,
            Restrictions = new Dictionary<string, string> { ["reason"] = reason }
        };

    private SimpleEpisode CreateEpisode(string id, int daysAgo, bool isPlayable = true) =>
        new()
        {
            Id = id,
            Name = _fixture.CreateTitle(),
            ReleaseDate = DomainTestFixture.UtcDateDaysAgo(daysAgo).ToString("yyyy-MM-dd"),
            Type = ItemType.Episode,
            IsPlayable = isPlayable
        };
}
