using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using RedditPodcastPoster.EpisodeLookup;
using RedditPodcastPoster.Episodes.Adapters;
using RedditPodcastPoster.Episodes.TestSupport;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.Models.Episodes;
using RedditPodcastPoster.Models.Podcasts;
using RedditPodcastPoster.PodcastServices.Abstractions;
using RedditPodcastPoster.PodcastServices.Abstractions.Models;
using RedditPodcastPoster.PodcastServices.Spotify.Enrichers;
using RedditPodcastPoster.PodcastServices.Spotify.Models;
using RedditPodcastPoster.PodcastServices.Spotify.Resolvers;
using RedditPodcastPoster.Text;
using RedditPodcastPoster.Text.Sanitisers;
using SpotifyAPI.Web;

namespace RedditPodcastPoster.PodcastServices.Spotify.Tests.BusinessRules.Enrichers;

/// <summary>#2141: the later-release audio rule of #2107 applies to Spotify enrichment too.</summary>
public class SpotifyEpisodeEnricherReleaseIntervalRules
{
    private readonly DomainTestFixture _fixture = new();
    private readonly Podcast _podcast;
    private readonly DateTime _thisWeek;
    private readonly TimeSpan _length;
    private readonly string _title;

    public SpotifyEpisodeEnricherReleaseIntervalRules()
    {
        _podcast = _fixture.CreatePodcast();
        _podcast.YouTubePublicationOffset = null;
        _podcast.ReleaseAuthority = Service.YouTube;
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
        "When a video-only episode is enriched from Spotify, audio released a usual release interval or more after it " +
        "is not attached, because it belongs to a later release (#2141).")]
    public async Task later_releases_audio_is_not_attached()
    {
        // Arrange
        var video = Video(_thisWeek.AddDays(-7));
        var later = Candidate(_thisWeek);

        // Act
        await Enrich(video, [video, .. WeeklyHistory()], later);

        // Assert
        EpisodeServicePresence.SpotifyEpisodeId(video).Should().BeNullOrEmpty();
    }

    [Theory(DisplayName =
        "When a video-only episode is enriched from Spotify, audio released within the show's usual release interval " +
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
        EpisodeServicePresence.SpotifyEpisodeId(video).Should().Be(audio.Id);
    }

    [Fact(DisplayName =
        "When the Spotify catalogue holds both the video's own audio and a later release's, the video's own is " +
        "attached (#2141).")]
    public async Task own_weeks_audio_is_chosen_over_a_later_one()
    {
        // Arrange
        var video = Video(_thisWeek.AddDays(-7));
        var own = Candidate(_thisWeek.AddDays(-7));

        // Act
        await Enrich(video, [video, .. WeeklyHistory()], Candidate(_thisWeek), own);

        // Assert
        EpisodeServicePresence.SpotifyEpisodeId(video).Should().Be(own.Id);
    }

    [Fact(DisplayName =
        "A show with too few stored releases has no usual release interval, so Spotify audio is attached as before " +
        "(#2141).")]
    public async Task unknown_interval_refuses_nothing()
    {
        // Arrange
        var video = Video(_thisWeek.AddDays(-7));
        var audio = Candidate(_thisWeek);

        // Act
        await Enrich(video, [video], audio);

        // Assert
        EpisodeServicePresence.SpotifyEpisodeId(video).Should().Be(audio.Id);
    }

    private FullEpisode Candidate(DateTime release)
    {
        var id = _fixture.CreateSpotifyId();
        return new FullEpisode
        {
            Id = id,
            Name = _title,
            HtmlDescription = _fixture.CreateTitle(8),
            DurationMs = (int)_length.TotalMilliseconds,
            ReleaseDate = release.ToString("yyyy-MM-dd"),
            IsPlayable = true,
            ExternalUrls = new Dictionary<string, string> { ["spotify"] = _fixture.DefaultSpotifyUrl(id).ToString() },
            Images = []
        };
    }

    private Task Enrich(Episode episode, List<Episode> stored, params FullEpisode[] catalogue) =>
        new SpotifyEpisodeEnricher(
                new CatalogueResolver(catalogue),
                EpisodeDomainTestServices.CreatePlatformMatcher(),
                new SpotifyEpisodeAdapter(),
                EpisodeDomainTestServices.CreateEnrichmentApplicator(),
                new SpotifyExpensiveQuerySideEffect(NullLogger<SpotifyExpensiveQuerySideEffect>.Instance),
                new HtmlSanitiser(NullLogger<HtmlSanitiser>.Instance),
                new CatalogueLookupMisses(),
                NullLogger<SpotifyEpisodeEnricher>.Instance)
            .Enrich(new EnrichmentRequest(_podcast, stored, episode), new IndexingContext(), new EnrichmentContext());

    /// <summary>Answers with the first catalogue item the enricher's reducer lets through.</summary>
    private sealed class CatalogueResolver(FullEpisode[] catalogue) : ISpotifyEpisodeResolver
    {
        public Task<FindEpisodeResponse> FindEpisode(
            FindSpotifyEpisodeRequest request,
            IndexingContext indexingContext,
            Func<SimpleEpisode, bool>? reducer = null,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(new FindEpisodeResponse(catalogue.FirstOrDefault(x => reducer!(new SimpleEpisode
            {
                Id = x.Id,
                Name = x.Name,
                DurationMs = x.DurationMs,
                ReleaseDate = x.ReleaseDate
            }))));
    }
}
