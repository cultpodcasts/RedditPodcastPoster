using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using RedditPodcastPoster.EpisodeLookup;
using RedditPodcastPoster.Episodes.Adapters;
using RedditPodcastPoster.Episodes.TestSupport;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.Models.Episodes;
using RedditPodcastPoster.Models.Podcasts;
using RedditPodcastPoster.PodcastServices.Abstractions;
using RedditPodcastPoster.PodcastServices.Abstractions.Models;
using RedditPodcastPoster.PodcastServices.Apple.Enrichers;
using RedditPodcastPoster.PodcastServices.Apple.Models;
using RedditPodcastPoster.PodcastServices.Apple.Resolvers;

namespace RedditPodcastPoster.PodcastServices.Apple.Tests.BusinessRules.Enrichers;

/// <summary>#2141: the later-release audio rule of #2107 applies to Apple enrichment too.</summary>
public class AppleEpisodeEnricherReleaseIntervalRules
{
    private readonly DomainTestFixture _fixture = new();
    private readonly Podcast _podcast;
    private readonly DateTime _thisWeek;
    private readonly TimeSpan _length;
    private readonly string _title;

    public AppleEpisodeEnricherReleaseIntervalRules()
    {
        _podcast = _fixture.CreatePodcast();
        _podcast.YouTubePublicationOffset = null;
        _podcast.ReleaseAuthority = Service.YouTube;
        _podcast.AppleId = _fixture.CreateAppleId();
        _thisWeek = DomainTestFixture.UtcAtTime(-2, _fixture.CreateNonMidnightTimeOfDay());
        _length = TimeSpan.FromMinutes(45);
        _title = _fixture.CreateTitle(6);
    }

    private Episode Video(DateTime release) =>
        _fixture.CreateStoredEpisode(_podcast, e =>
        {
            e.Title = _title;
            e.Length = _length;
            e.ReleaseUtc = release;
            EpisodeServicePresence.SetYouTubeIdentity(e, _fixture.CreateYouTubeId());
        });

    /// <summary>Earlier weeks, each already holding both its video and its audio.</summary>
    private List<Episode> WeeklyHistory() =>
        Enumerable.Range(2, 4).Select(week =>
        {
            var episode = Video(_thisWeek.AddDays(-7 * week));
            EpisodeServicePresence.SetSpotifyIdentity(episode, _fixture.CreateSpotifyId());
            EpisodeServicePresence.SetAppleIdentity(episode, _fixture.CreateAppleId());
            return episode;
        }).ToList();

    [Fact(DisplayName =
        "When a video-only episode is enriched from Apple, audio released a usual release interval or more after it " +
        "is not attached, because it belongs to a later release (#2141).")]
    public async Task later_releases_audio_is_not_attached()
    {
        // Arrange
        var video = Video(_thisWeek.AddDays(-7));
        var later = Candidate(_thisWeek);

        // Act
        await Enrich(video, [video, .. WeeklyHistory()], later);

        // Assert
        (EpisodeServicePresence.AppleEpisodeId(video) ?? 0).Should().Be(0);
    }

    [Theory(DisplayName =
        "When a video-only episode is enriched from Apple, audio released within the show's usual release interval " +
        "is attached as before (#2141).")]
    [InlineData(0)]
    [InlineData(2)]
    public async Task audio_within_the_usual_interval_is_attached(int daysAfterVideo)
    {
        // Arrange
        var video = Video(_thisWeek.AddDays(-daysAfterVideo));
        var audio = Candidate(_thisWeek);

        // Act
        await Enrich(video, [video, .. WeeklyHistory()], audio);

        // Assert
        (EpisodeServicePresence.AppleEpisodeId(video) ?? 0).Should().Be(audio.Id);
    }

    [Fact(DisplayName =
        "When the Apple catalogue holds both the video's own audio and a later release's, the video's own is " +
        "attached (#2141).")]
    public async Task own_weeks_audio_is_chosen_over_a_later_one()
    {
        // Arrange
        var video = Video(_thisWeek.AddDays(-7));
        var own = Candidate(_thisWeek.AddDays(-7));

        // Act
        await Enrich(video, [video, .. WeeklyHistory()], Candidate(_thisWeek), own);

        // Assert
        (EpisodeServicePresence.AppleEpisodeId(video) ?? 0).Should().Be(own.Id);
    }

    [Fact(DisplayName =
        "A show with too few stored releases has no usual release interval, so Apple audio is attached as before " +
        "(#2141).")]
    public async Task unknown_interval_refuses_nothing()
    {
        // Arrange
        var video = Video(_thisWeek.AddDays(-7));
        var audio = Candidate(_thisWeek);

        // Act
        await Enrich(video, [video], audio);

        // Assert
        (EpisodeServicePresence.AppleEpisodeId(video) ?? 0).Should().Be(audio.Id);
    }

    private AppleEpisode Candidate(DateTime release)
    {
        var id = _fixture.CreateAppleId();
        return new AppleEpisode(
            id,
            _title,
            release,
            _length,
            new Uri($"https://podcasts.apple.com/podcast/id{_podcast.AppleId}?i={id}"),
            _fixture.CreateTitle(8),
            false);
    }

    private Task Enrich(Episode episode, List<Episode> stored, params AppleEpisode[] catalogue) =>
        new AppleEpisodeEnricher(
                Mock.Of<IApplePodcastEnricher>(),
                new CatalogueResolver(catalogue),
                EpisodeDomainTestServices.CreatePlatformMatcher(),
                new AppleEpisodeAdapter(),
                EpisodeDomainTestServices.CreateEnrichmentApplicator(),
                new CatalogueLookupMisses(),
                NullLogger<AppleEpisodeEnricher>.Instance)
            .Enrich(new EnrichmentRequest(_podcast, stored, episode), new IndexingContext(), new EnrichmentContext());

    /// <summary>Answers with the first catalogue item the enricher's reducer lets through.</summary>
    private sealed class CatalogueResolver(AppleEpisode[] catalogue) : IAppleEpisodeResolver
    {
        public Task<AppleEpisode?> FindEpisode(
            FindAppleEpisodeRequest request,
            IndexingContext indexingContext,
            Func<AppleEpisode, bool>? reducer = null,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(catalogue.FirstOrDefault(x => reducer!(x)));
    }
}
