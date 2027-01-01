using System.Linq.Expressions;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Moq;
using Moq.AutoMock;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.Models.Episodes;
using RedditPodcastPoster.Models.Films;
using RedditPodcastPoster.Models.TvShows;
using RedditPodcastPoster.Models.Podcasts;
using RedditPodcastPoster.Models.Services;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using RedditPodcastPoster.PodcastServices.Abstractions;
using RedditPodcastPoster.PodcastServices.Abstractions.Models;
using RedditPodcastPoster.PodcastServices.Tests.Support;
using RedditPodcastPoster.PodcastServices.Updaters;
using RedditPodcastPoster.UrlSubmission.Categorisation;
using RedditPodcastPoster.UrlSubmission.Models;
using RedditPodcastPoster.UrlSubmission.Services;
using RedditPodcastPoster.Models.YouTube;
using RedditPodcastPoster.Models.News;
using RedditPodcastPoster.Episodes.TestSupport.Fakes;

namespace RedditPodcastPoster.PodcastServices.Tests.BusinessRules.Indexing;

/// <summary>
/// After a podcast episode is moved to a film, news report, or TV episode, the feed item can still
/// sit inside the index window. The indexer must not save it again under a new episode id.
/// </summary>
public class IndexerSkipsCatalogueOwnedUrlsRules
{
    private static readonly DateTime ReleasedSince = DomainTestFixture.UtcDateDaysAgo(400);
    private static readonly DateTime EpisodeRelease = DomainTestFixture.UtcDateDaysAgo(30);

    private readonly DomainTestFixture _fixture = new();

    public static TheoryData<string, string> OwnedServiceAndKind() =>
        new()
        {
            { ServiceKeys.YouTube, SubmitClassification.Film },
            { ServiceKeys.Spotify, SubmitClassification.TvShowEpisode },
            { ServiceKeys.Apple, SubmitClassification.NewsReport }
        };

    [Theory(DisplayName =
        "When a newly found episode's YouTube, Spotify, or Apple URL is already stored on a film, TV episode, or news report, the indexer does not save that episode and logs the stable skip prefix, because the feed item was moved out of the podcast and must not be re-added.")]
    [MemberData(nameof(OwnedServiceAndKind))]
    public async Task newly_found_episode_with_a_catalogue_owned_service_url_is_not_saved(
        string serviceKey,
        string contentKind)
    {
        // Arrange
        var logger = new CapturedInformationLogger();
        var harness = new PodcastUpdaterTestHarness(logger: logger);
        var podcast = _fixture.CreateSpotifyPrimaryPodcast(_fixture.CreateSpotifyId());
        harness.PodcastRepository.Seed(podcast);
        var discovered = CreateDiscoveredEpisode(serviceKey);
        var ownedUrl = EpisodeServicePresence.TryGetUrl(discovered, serviceKey)!;
        harness.UrlMembershipLookup
            .Setup(x => x.FindCatalogueServiceUrlOwner(ownedUrl, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new CatalogueServiceUrlOwner(contentKind, ParentName: null));
        harness.EpisodeProvider
            .Setup(x => x.GetEpisodes(podcast, It.IsAny<IEnumerable<Episode>>(), It.IsAny<IndexingContext>()))
            .ReturnsAsync([discovered]);

        // Act
        await harness.Updater.Update(
            podcast,
            enrichOnly: false,
            PodcastUpdaterTestHarness.DefaultIndexingContext(ReleasedSince));

        // Assert
        harness.EpisodeRepository.SavedEpisodes.Should().NotContain(episode => episode.Id == discovered.Id);
        harness.EpisodeEnricher.Verify(
            x => x.EnrichEpisodes(
                It.IsAny<PodcastBase>(),
                It.IsAny<IEnumerable<Episode>>(),
                It.Is<IList<Episode>>(episodes => episodes.All(episode => episode.Id != discovered.Id)),
                It.IsAny<IndexingContext>()),
            Times.Once);
        var skip = logger.Messages.Should().ContainSingle(message =>
            message.StartsWith(PodcastUpdater.CatalogueOwnedUrlSkippedMessagePrefix, StringComparison.Ordinal))
            .Which;
        skip.Should().Contain(contentKind);
        skip.Should().Contain(discovered.Id.ToString());
        PodcastUpdater.CatalogueOwnedUrlSkippedMessagePrefix.Should().Be("Indexer skipped catalogue-owned URL:");
    }

    [Fact(DisplayName =
        "When one newly found episode's service URL is catalogue-owned and another is not, the indexer saves only the unowned episode, because the ownership check applies per new item.")]
    public async Task only_the_unowned_new_episode_is_saved()
    {
        // Arrange
        var logger = new CapturedInformationLogger();
        var harness = new PodcastUpdaterTestHarness(logger: logger);
        var podcast = _fixture.CreateSpotifyPrimaryPodcast(_fixture.CreateSpotifyId());
        harness.PodcastRepository.Seed(podcast);
        var owned = _fixture.CreateSpotifyCatalogueEpisode(b => b
            .WithRelease(EpisodeRelease)
            .WithDuration(_fixture.CreateDuration()));
        var free = _fixture.CreateSpotifyCatalogueEpisode(b => b
            .WithRelease(EpisodeRelease)
            .WithDuration(_fixture.CreateDuration()));
        var ownedUrl = EpisodeServicePresence.TryGetUrl(owned, ServiceKeys.Spotify)!;
        harness.UrlMembershipLookup
            .Setup(x => x.FindCatalogueServiceUrlOwner(ownedUrl, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new CatalogueServiceUrlOwner(SubmitClassification.Film, ParentName: null));
        harness.EpisodeProvider
            .Setup(x => x.GetEpisodes(podcast, It.IsAny<IEnumerable<Episode>>(), It.IsAny<IndexingContext>()))
            .ReturnsAsync([owned, free]);

        // Act
        await harness.Updater.Update(
            podcast,
            enrichOnly: false,
            PodcastUpdaterTestHarness.DefaultIndexingContext(ReleasedSince));

        // Assert
        harness.EpisodeRepository.SavedEpisodes.Select(episode => episode.Id)
            .Should().ContainSingle().Which.Should().Be(free.Id);
        logger.Messages.Should().ContainSingle(message =>
                message.StartsWith(PodcastUpdater.CatalogueOwnedUrlSkippedMessagePrefix, StringComparison.Ordinal))
            .Which.Should().Contain(owned.Id.ToString());
    }

    [Fact(DisplayName =
        "When a newly found episode's service URL is not stored on a film, TV episode, or news report, the indexer still saves it, because catalogue ownership is the only reason to drop a new feed item.")]
    public async Task newly_found_episode_with_an_unowned_service_url_is_saved()
    {
        // Arrange
        var harness = new PodcastUpdaterTestHarness();
        var podcast = _fixture.CreateSpotifyPrimaryPodcast(_fixture.CreateSpotifyId());
        harness.PodcastRepository.Seed(podcast);
        var discovered = _fixture.CreateSpotifyCatalogueEpisode(b => b
            .WithRelease(EpisodeRelease)
            .WithDuration(_fixture.CreateDuration()));
        harness.EpisodeProvider
            .Setup(x => x.GetEpisodes(podcast, It.IsAny<IEnumerable<Episode>>(), It.IsAny<IndexingContext>()))
            .ReturnsAsync([discovered]);

        // Act
        await harness.Updater.Update(
            podcast,
            enrichOnly: false,
            PodcastUpdaterTestHarness.DefaultIndexingContext(ReleasedSince));

        // Assert
        harness.EpisodeRepository.SavedEpisodes.Select(episode => episode.Id)
            .Should().Contain(discovered.Id);
        harness.UrlMembershipLookup.Verify(
            x => x.FindCatalogueServiceUrlOwner(
                EpisodeServicePresence.TryGetUrl(discovered, ServiceKeys.Spotify)!,
                It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Fact(DisplayName =
        "When the feed item matches an episode already stored on the podcast, the indexer does not consult catalogue URL ownership, because the check is only for newly found items.")]
    public async Task existing_episode_matched_from_the_feed_is_not_treated_as_catalogue_owned()
    {
        // Arrange
        var harness = new PodcastUpdaterTestHarness();
        var podcast = _fixture.CreateSpotifyPrimaryPodcast(_fixture.CreateSpotifyId());
        harness.PodcastRepository.Seed(podcast);
        var stored = _fixture.CreateStoredEpisodeWithSpotifyOnly(podcast, release: EpisodeRelease);
        harness.EpisodeRepository.Seed(stored);
        var spotifyId = EpisodeServicePresence.SpotifyEpisodeId(stored)!;
        var discovered = _fixture.CreateSpotifyCatalogueEpisode(b => b
            .WithSpotifyId(spotifyId)
            .WithSpotifyUrl(EpisodeServicePresence.TryGetUrl(stored, ServiceKeys.Spotify)!)
            .WithRelease(EpisodeRelease)
            .WithDuration(stored.Length)
            .WithTitle(stored.Title));
        harness.EpisodeProvider
            .Setup(x => x.GetEpisodes(podcast, It.IsAny<IEnumerable<Episode>>(), It.IsAny<IndexingContext>()))
            .ReturnsAsync([discovered]);

        // Act
        await harness.Updater.Update(
            podcast,
            enrichOnly: false,
            PodcastUpdaterTestHarness.DefaultIndexingContext(ReleasedSince));

        // Assert
        harness.UrlMembershipLookup.Verify(
            x => x.FindCatalogueServiceUrlOwner(It.IsAny<Uri>(), It.IsAny<CancellationToken>()),
            Times.Never);
        harness.EpisodeRepository.SavedEpisodes.Select(episode => episode.Id)
            .Should().OnlyContain(id => id == stored.Id);
    }

    [Fact(DisplayName =
        "When a newly found episode's YouTube URL is a film trailer's URL, the indexer does not save it and logs the skip as Film, because attaching an episode as a trailer deletes its row and the feed must not bring it back (#1089).")]
    public async Task newly_found_episode_whose_youtube_url_is_a_film_trailer_is_not_saved()
    {
        // Arrange
        var logger = new CapturedInformationLogger();
        var harness = new PodcastUpdaterTestHarness(logger: logger);
        var podcast = _fixture.CreateSpotifyPrimaryPodcast(_fixture.CreateSpotifyId());
        harness.PodcastRepository.Seed(podcast);
        var discovered = CreateDiscoveredEpisode(ServiceKeys.YouTube);
        var film = new Film(_fixture.CreateTitle())
        {
            Trailers =
            [
                new FilmTrailer
                {
                    Id = discovered.Id,
                    Title = discovered.Title,
                    Url = EpisodeServicePresence.TryGetUrl(discovered, ServiceKeys.YouTube)!
                }
            ]
        };
        var lookupMocker = new AutoMocker();
        lookupMocker.Use(Options.Create(new SubmitContentTypesOptions()));
        lookupMocker.GetMock<IFilmRepository>()
            .Setup(x => x.GetBy(It.IsAny<Expression<Func<Film, bool>>>()))
            .ReturnsAsync((Expression<Func<Film, bool>> predicate) => predicate.Compile()(film) ? film : null);
        var lookup = lookupMocker.CreateInstance<UrlMembershipLookup>();
        harness.UrlMembershipLookup
            .Setup(x => x.FindCatalogueServiceUrlOwner(It.IsAny<Uri>(), It.IsAny<CancellationToken>()))
            .Returns((Uri url, CancellationToken token) => lookup.FindCatalogueServiceUrlOwner(url, token));
        harness.EpisodeProvider
            .Setup(x => x.GetEpisodes(podcast, It.IsAny<IEnumerable<Episode>>(), It.IsAny<IndexingContext>()))
            .ReturnsAsync([discovered]);

        // Act
        await harness.Updater.Update(
            podcast,
            enrichOnly: false,
            PodcastUpdaterTestHarness.DefaultIndexingContext(ReleasedSince));

        // Assert
        harness.EpisodeRepository.SavedEpisodes.Should().NotContain(episode => episode.Id == discovered.Id);
        logger.Messages.Should().ContainSingle(message =>
                message.StartsWith(PodcastUpdater.CatalogueOwnedUrlSkippedMessagePrefix, StringComparison.Ordinal))
            .Which.Should().Contain(SubmitClassification.Film).And.Contain(discovered.Id.ToString());
    }

    [Fact(DisplayName =
        "When a newly found Spotify-only episode matches a YouTube-sourced film trailer's stored Spotify URL and id, the indexer does not save it and logs the skip as Film, because attach keeps source-platform links so a Spotify re-find before enrichment cannot bring the trailer back (#1223).")]
    public async Task newly_found_spotify_only_episode_matching_youtube_sourced_trailer_is_not_saved()
    {
        // Arrange
        var logger = new CapturedInformationLogger();
        var harness = new PodcastUpdaterTestHarness(logger: logger);
        var podcast = _fixture.CreateSpotifyPrimaryPodcast(_fixture.CreateSpotifyId());
        harness.PodcastRepository.Seed(podcast);
        var discovered = CreateDiscoveredEpisode(ServiceKeys.Spotify);
        var spotifyId = EpisodeServicePresence.SpotifyEpisodeId(discovered)!;
        var spotifyUrl = EpisodeServicePresence.TryGetUrl(discovered, ServiceKeys.Spotify)!;
        var youTubeId = _fixture.CreateYouTubeId();
        var film = new Film(_fixture.CreateTitle())
        {
            Trailers =
            [
                new FilmTrailer
                {
                    Id = discovered.Id,
                    Title = discovered.Title,
                    Url = _fixture.DefaultYouTubeUrl(youTubeId),
                    Ids = new EpisodeIds
                    {
                        Spotify = spotifyId,
                        YouTube = youTubeId
                    },
                    Services = new Dictionary<string, ServiceLink>(StringComparer.Ordinal)
                    {
                        [ServiceKeys.YouTube] = new() { Url = _fixture.DefaultYouTubeUrl(youTubeId) },
                        [ServiceKeys.Spotify] = new() { Url = spotifyUrl }
                    }
                }
            ]
        };
        var lookupMocker = new AutoMocker();
        lookupMocker.Use(Options.Create(new SubmitContentTypesOptions()));
        lookupMocker.GetMock<IFilmRepository>()
            .Setup(x => x.GetBy(It.IsAny<Expression<Func<Film, bool>>>()))
            .ReturnsAsync((Expression<Func<Film, bool>> predicate) => predicate.Compile()(film) ? film : null);
        var lookup = lookupMocker.CreateInstance<UrlMembershipLookup>();
        harness.UrlMembershipLookup
            .Setup(x => x.FindCatalogueServiceUrlOwner(It.IsAny<Uri>(), It.IsAny<CancellationToken>()))
            .Returns((Uri url, CancellationToken token) => lookup.FindCatalogueServiceUrlOwner(url, token));
        harness.EpisodeProvider
            .Setup(x => x.GetEpisodes(podcast, It.IsAny<IEnumerable<Episode>>(), It.IsAny<IndexingContext>()))
            .ReturnsAsync([discovered]);

        // Act
        await harness.Updater.Update(
            podcast,
            enrichOnly: false,
            PodcastUpdaterTestHarness.DefaultIndexingContext(ReleasedSince));

        // Assert
        harness.EpisodeRepository.SavedEpisodes.Should().NotContain(episode => episode.Id == discovered.Id);
        logger.Messages.Should().ContainSingle(message =>
                message.StartsWith(PodcastUpdater.CatalogueOwnedUrlSkippedMessagePrefix, StringComparison.Ordinal))
            .Which.Should().Contain(SubmitClassification.Film).And.Contain(discovered.Id.ToString());
    }

    [Fact(DisplayName =
        "When a newly found Spotify-only episode matches a YouTube-sourced film trailer's Ids.Spotify and the trailer's Services map has YouTube only, the indexer does not save it, because Compile() must match on ids before indexing a missing Services[spotify] key (#1223).")]
    public async Task newly_found_spotify_only_episode_matching_trailer_ids_with_youtube_only_services_is_not_saved()
    {
        // Arrange
        var logger = new CapturedInformationLogger();
        var harness = new PodcastUpdaterTestHarness(logger: logger);
        var podcast = _fixture.CreateSpotifyPrimaryPodcast(_fixture.CreateSpotifyId());
        harness.PodcastRepository.Seed(podcast);
        var discovered = CreateDiscoveredEpisode(ServiceKeys.Spotify);
        var spotifyId = EpisodeServicePresence.SpotifyEpisodeId(discovered)!;
        var youTubeId = _fixture.CreateYouTubeId();
        var film = new Film(_fixture.CreateTitle())
        {
            Trailers =
            [
                new FilmTrailer
                {
                    Id = discovered.Id,
                    Title = discovered.Title,
                    Url = _fixture.DefaultYouTubeUrl(youTubeId),
                    Ids = new EpisodeIds
                    {
                        Spotify = spotifyId,
                        YouTube = youTubeId
                    },
                    Services = new Dictionary<string, ServiceLink>(StringComparer.Ordinal)
                    {
                        [ServiceKeys.YouTube] = new() { Url = _fixture.DefaultYouTubeUrl(youTubeId) }
                    }
                }
            ]
        };
        var lookupMocker = new AutoMocker();
        lookupMocker.Use(Options.Create(new SubmitContentTypesOptions()));
        lookupMocker.GetMock<IFilmRepository>()
            .Setup(x => x.GetBy(It.IsAny<Expression<Func<Film, bool>>>()))
            .ReturnsAsync((Expression<Func<Film, bool>> predicate) => predicate.Compile()(film) ? film : null);
        var lookup = lookupMocker.CreateInstance<UrlMembershipLookup>();
        harness.UrlMembershipLookup
            .Setup(x => x.FindCatalogueServiceUrlOwner(It.IsAny<Uri>(), It.IsAny<CancellationToken>()))
            .Returns((Uri url, CancellationToken token) => lookup.FindCatalogueServiceUrlOwner(url, token));
        harness.EpisodeProvider
            .Setup(x => x.GetEpisodes(podcast, It.IsAny<IEnumerable<Episode>>(), It.IsAny<IndexingContext>()))
            .ReturnsAsync([discovered]);

        // Act
        await harness.Updater.Update(
            podcast,
            enrichOnly: false,
            PodcastUpdaterTestHarness.DefaultIndexingContext(ReleasedSince));

        // Assert
        harness.EpisodeRepository.SavedEpisodes.Should().NotContain(episode => episode.Id == discovered.Id);
        logger.Messages.Should().ContainSingle(message =>
                message.StartsWith(PodcastUpdater.CatalogueOwnedUrlSkippedMessagePrefix, StringComparison.Ordinal))
            .Which.Should().Contain(SubmitClassification.Film).And.Contain(discovered.Id.ToString());
    }


    [Theory(DisplayName =
        "When a newly found episode's YouTube URL is already an additionalYouTube upload on a film, news report, TV episode or podcast episode, the indexer does not save it, because the source row was deleted on attach and must not come back (RPP #1411 / #1068).")]
    [InlineData("Film")]
    [InlineData("NewsReport")]
    [InlineData("TvShowEpisode")]
    [InlineData("Episode")]
    public async Task newly_found_episode_whose_youtube_url_is_an_alternate_is_not_saved(string contentKind)
    {
        // Arrange
        var logger = new CapturedInformationLogger();
        var harness = new PodcastUpdaterTestHarness(logger: logger);
        var podcast = _fixture.CreateSpotifyPrimaryPodcast(_fixture.CreateSpotifyId());
        harness.PodcastRepository.Seed(podcast);
        var discovered = CreateDiscoveredEpisode(ServiceKeys.YouTube);
        var url = EpisodeServicePresence.TryGetUrl(discovered, ServiceKeys.YouTube)!;
        var youTubeId = EpisodeServicePresence.YouTubeEpisodeId(discovered)!;
        var alternate = new YouTubeAlternate { YouTubeId = youTubeId, Url = url, AddedAt = DateTime.UtcNow };
        var lookupMocker = new AutoMocker();
        lookupMocker.Use(Options.Create(new SubmitContentTypesOptions()));
        if (contentKind == SubmitClassification.Film)
        {
            var film = new Film(_fixture.CreateTitle()) { AdditionalYouTube = [alternate] };
            lookupMocker.GetMock<IFilmRepository>()
                .Setup(x => x.GetBy(It.IsAny<Expression<Func<Film, bool>>>()))
                .ReturnsAsync((Expression<Func<Film, bool>> predicate) => predicate.Compile()(film) ? film : null);
        }
        else if (contentKind == SubmitClassification.NewsReport)
        {
            var report = new NewsReport(_fixture.CreateTitle())
            {
                NewsOrganisationName = _fixture.CreateTitle(),
                AdditionalYouTube = [alternate]
            };
            lookupMocker.GetMock<INewsReportRepository>()
                .Setup(x => x.GetBy(It.IsAny<Expression<Func<NewsReport, bool>>>()))
                .ReturnsAsync((Expression<Func<NewsReport, bool>> predicate) => predicate.Compile()(report) ? report : null);
        }
        else if (contentKind == SubmitClassification.TvShowEpisode)
        {
            var tv = new TvShowEpisode(_fixture.CreateTitle())
            {
                TvShowName = _fixture.CreateTitle(),
                AdditionalYouTube = [alternate]
            };
            lookupMocker.GetMock<ITvShowEpisodeRepository>()
                .Setup(x => x.GetBy(It.IsAny<Expression<Func<TvShowEpisode, bool>>>()))
                .ReturnsAsync((Expression<Func<TvShowEpisode, bool>> predicate) => predicate.Compile()(tv) ? tv : null);
        }
        else
        {
            var episodes = new InMemoryEpisodeRepository();
            var holder = _fixture.CreateYouTubeCatalogueEpisode();
            holder.AdditionalYouTube = [alternate];
            holder.Services = null;
            if (holder.Ids is not null)
            {
                holder.Ids.YouTube = null;
            }
            episodes.Seed(holder);
            lookupMocker.Use<IEpisodeRepository>(episodes);
        }

        var lookup = lookupMocker.CreateInstance<UrlMembershipLookup>();
        harness.UrlMembershipLookup
            .Setup(x => x.FindCatalogueServiceUrlOwner(It.IsAny<Uri>(), It.IsAny<CancellationToken>()))
            .Returns((Uri u, CancellationToken token) => lookup.FindCatalogueServiceUrlOwner(u, token));
        harness.EpisodeProvider
            .Setup(x => x.GetEpisodes(podcast, It.IsAny<IEnumerable<Episode>>(), It.IsAny<IndexingContext>()))
            .ReturnsAsync([discovered]);

        // Act
        await harness.Updater.Update(
            podcast,
            enrichOnly: false,
            PodcastUpdaterTestHarness.DefaultIndexingContext(ReleasedSince));

        // Assert
        harness.EpisodeRepository.SavedEpisodes.Should().NotContain(episode => episode.Id == discovered.Id);
        logger.Messages.Should().ContainSingle(message =>
                message.StartsWith(PodcastUpdater.CatalogueOwnedUrlSkippedMessagePrefix, StringComparison.Ordinal))
            .Which.Should().Contain(contentKind).And.Contain(discovered.Id.ToString());
    }

    private Episode CreateDiscoveredEpisode(string serviceKey) =>
        serviceKey switch
        {
            ServiceKeys.YouTube => _fixture.CreateYouTubeCatalogueEpisode(b => b
                .WithRelease(EpisodeRelease)
                .WithDuration(_fixture.CreateDuration())),
            ServiceKeys.Spotify => _fixture.CreateSpotifyCatalogueEpisode(b => b
                .WithRelease(EpisodeRelease)
                .WithDuration(_fixture.CreateDuration())),
            ServiceKeys.Apple => _fixture.CreateAppleCatalogueEpisode(b => b
                .WithRelease(EpisodeRelease)
                .WithDuration(_fixture.CreateDuration())),
            _ => throw new ArgumentOutOfRangeException(nameof(serviceKey), serviceKey, null)
        };

    private sealed class CapturedInformationLogger : ILogger<PodcastUpdater>
    {
        public List<string> Messages { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (logLevel == LogLevel.Information)
            {
                Messages.Add(formatter(state, exception));
            }
        }
    }
}
