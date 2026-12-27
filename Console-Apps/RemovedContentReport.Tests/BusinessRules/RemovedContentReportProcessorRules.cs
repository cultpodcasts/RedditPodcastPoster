using System.Linq.Expressions;
using FluentAssertions;
using Moq;
using Moq.AutoMock;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.Models.Episodes;
using RedditPodcastPoster.Models.Podcasts;
using RedditPodcastPoster.Models.Services;
using RedditPodcastPoster.Models.TvShows;
using RedditPodcastPoster.Models.YouTube;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using RedditPodcastPoster.PodcastServices.YouTube.Thumbnails;
using RemovedContentReport;
using RemovedContentReport.Detection;
using Xunit;

namespace RemovedContentReport.Tests.BusinessRules;

public class RemovedContentReportProcessorRules
{
    private readonly DomainTestFixture _fixture = new();
    private readonly AutoMocker _mocker = new();
    private readonly Podcast _podcast;
    private IReadOnlyCollection<string> _askedIds = [];
    private int _askedBudget;

    public RemovedContentReportProcessorRules()
    {
        _podcast = _fixture.CreatePodcast();
        _mocker.GetMock<IPodcastRepository>().Setup(r => r.GetPodcast(_podcast.Id)).ReturnsAsync(_podcast);
        GivenEpisodes();
        GivenYouTubeAnswers(YouTubeUploadState.NotReturned);
    }

    private void GivenEpisodes(params Episode[] episodes) =>
        _mocker.GetMock<IEpisodeRepository>()
            .Setup(r => r.GetByPodcastId(_podcast.Id, It.IsAny<Expression<Func<Episode, bool>>>()))
            .Returns(episodes.ToAsyncEnumerable());

    private void GivenYouTubeAnswers(YouTubeUploadState state) =>
        _mocker.GetMock<IYouTubeVideoStatusReader>()
            .Setup(r => r.ReadAsync(It.IsAny<IEnumerable<string>>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((IEnumerable<string> ids, int budget, CancellationToken _) =>
            {
                _askedIds = ids.ToArray();
                _askedBudget = budget;
                var distinct = ids.Distinct().ToArray();
                return new YouTubeStatusReadResult(
                    distinct.ToDictionary(id => id, id => new YouTubeUploadSignal(id, state, "from test")),
                    Calls: distinct.Length == 0 ? 0 : 1,
                    QuotaUnits: distinct.Length == 0 ? 0 : 1,
                    QuotaExhausted: false,
                    BudgetReached: false);
            });

    private void GivenOnlyAvailable(string availableId) =>
        _mocker.GetMock<IYouTubeVideoStatusReader>()
            .Setup(r => r.ReadAsync(It.IsAny<IEnumerable<string>>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((IEnumerable<string> ids, int _, CancellationToken _) =>
            {
                _askedIds = ids.ToArray();
                return new YouTubeStatusReadResult(
                    ids.Distinct().ToDictionary(id => id, id => new YouTubeUploadSignal(id,
                        id == availableId ? YouTubeUploadState.Available : YouTubeUploadState.NotReturned,
                        "from test")),
                    Calls: 1, QuotaUnits: 1, QuotaExhausted: false, BudgetReached: false);
            });

    private RemovedContentReportRequest ById(Action<RemovedContentReportRequest>? customise = null)
    {
        var request = new RemovedContentReportRequest { PodcastId = _podcast.Id };
        customise?.Invoke(request);
        return request;
    }

    private async Task<(int Exit, string Report)> Run(RemovedContentReportRequest request)
    {
        var sut = _mocker.CreateInstance<RemovedContentReportProcessor>();
        var output = new StringWriter();
        var exit = await sut.Run(request, output);
        return (exit, output.ToString());
    }

    [Fact(DisplayName =
        "The report never writes: no episode or podcast is saved, deleted or replaced, because slice A is a " +
        "read-only report and a removal is a later curator decision.")]
    public async Task report_never_writes_anything()
    {
        // Arrange
        GivenEpisodes(_fixture.CreateStoredEpisodeWithYouTubeOnly(_podcast), _fixture.CreateStoredEpisodeWithYouTubeOnly(_podcast));

        // Act
        var (exit, report) = await Run(ById());

        // Assert
        exit.Should().Be(0);
        report.Should().Contain("READ-ONLY");
        var episodes = _mocker.GetMock<IEpisodeRepository>();
        episodes.Verify(r => r.Save(It.IsAny<Episode>()), Times.Never);
        episodes.Verify(r => r.Save(It.IsAny<IEnumerable<Episode>>()), Times.Never);
        episodes.Verify(r => r.Delete(It.IsAny<Guid>(), It.IsAny<Guid>()), Times.Never);
        episodes.Verify(r => r.DeleteMany(It.IsAny<Guid>(), It.IsAny<IReadOnlyCollection<Episode>>()), Times.Never);
        episodes.Verify(r => r.TryReplace(It.IsAny<Episode>(), It.IsAny<string>()), Times.Never);
        var podcasts = _mocker.GetMock<IPodcastRepository>();
        podcasts.Verify(r => r.Save(It.IsAny<Podcast>()), Times.Never);
        podcasts.Verify(r => r.Delete(It.IsAny<Guid>()), Times.Never);
    }

    [Fact(DisplayName =
        "A YouTube-only episode whose video is gone is listed as likely removed with its evidence, because the " +
        "curator must see why before deciding.")]
    public async Task gone_youtube_only_episode_is_listed_with_evidence()
    {
        // Arrange
        var episode = _fixture.CreateStoredEpisodeWithYouTubeOnly(_podcast);
        GivenEpisodes(episode);

        // Act
        var (_, report) = await Run(ById());

        // Assert
        report.Should().Contain("LikelyRemoved");
        report.Should().Contain(episode.Title);
        report.Should().Contain(EpisodeServicePresence.YouTubeEpisodeId(episode)!);
        report.Should().Contain("not returned by videos.list");
    }

    [Fact(DisplayName =
        "An episode with a Spotify id and a gone YouTube video is reported partially unavailable, because " +
        "Spotify was not asked and may still play it.")]
    public async Task gone_youtube_with_a_spotify_id_is_partially_unavailable()
    {
        // Arrange
        GivenEpisodes(_fixture.CreateStoredEpisodeWithYouTubeAndSpotify(_podcast));

        // Act
        var (_, report) = await Run(ById());

        // Assert
        report.Should().Contain("PartiallyUnavailable");
        report.Should().NotContain("[LikelyRemoved");
        report.Should().Contain("not checked (give --check-spotify)");
    }

    [Fact(DisplayName =
        "The primary id and every YouTube alternate are asked of YouTube once each, within the quota budget, " +
        "because an available alternate keeps an episode available and the batch must stay cheap.")]
    public async Task primary_and_alternate_ids_are_asked_within_the_budget()
    {
        // Arrange
        var episode = _fixture.CreateStoredEpisodeWithYouTubeOnly(_podcast);
        var alternateId = _fixture.CreateYouTubeId();
        episode.AdditionalYouTube =
        [
            new YouTubeAlternate { YouTubeId = alternateId, Url = _fixture.DefaultYouTubeUrl(alternateId) }
        ];
        GivenEpisodes(episode);

        // Act
        await Run(ById(r => r.MaxQuotaUnits = 7));

        // Assert
        _askedIds.Should().BeEquivalentTo([EpisodeServicePresence.YouTubeEpisodeId(episode)!, alternateId]);
        _askedBudget.Should().Be(7);
    }

    [Fact(DisplayName =
        "The report states the quota units spent, because the batch must be accountable against the daily limit.")]
    public async Task report_states_quota_units_used()
    {
        // Arrange
        GivenEpisodes(_fixture.CreateStoredEpisodeWithYouTubeOnly(_podcast));

        // Act
        var (_, report) = await Run(ById());

        // Assert
        report.Should().Contain("quota units used 1 of budget 50");
    }

    [Fact(DisplayName =
        "A thumbnail probe that times out is reported as a failed check, never as an unusable image, because a " +
        "slow CDN says nothing about the image.")]
    public async Task thumbnail_timeout_is_not_reported_as_unusable()
    {
        // Arrange
        var youTubeId = _fixture.CreateYouTubeId();
        var episode = _fixture.CreateStoredEpisode(_podcast, e =>
        {
            EpisodeServicePresence.SetYouTubeIdentity(e, youTubeId);
            EpisodeServicePresence.Upsert(e, ServiceKeys.YouTube, _fixture.DefaultYouTubeUrl(youTubeId),
                _fixture.DefaultYouTubeImage(youTubeId));
        });
        GivenEpisodes(episode);
        _mocker.GetMock<IYouTubeThumbnailResolver>()
            .Setup(r => r.IsStoredImageUsableAsync(It.IsAny<Uri>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new TimeoutException());

        // Act
        var (_, report) = await Run(ById());

        // Assert
        report.Should().NotContain("no longer serves an image");
        report.Should().Contain("LikelyRemoved");
    }

    [Fact(DisplayName =
        "A thumbnail that fails its probe is shown as weak evidence next to a gone video, because it may " +
        "corroborate but never decide.")]
    public async Task unusable_thumbnail_is_listed_as_weak_evidence()
    {
        // Arrange
        var youTubeId = _fixture.CreateYouTubeId();
        var episode = _fixture.CreateStoredEpisode(_podcast, e =>
        {
            EpisodeServicePresence.SetYouTubeIdentity(e, youTubeId);
            EpisodeServicePresence.Upsert(e, ServiceKeys.YouTube, _fixture.DefaultYouTubeUrl(youTubeId),
                _fixture.DefaultYouTubeImage(youTubeId));
        });
        GivenEpisodes(episode);
        _mocker.GetMock<IYouTubeThumbnailResolver>()
            .Setup(r => r.IsStoredImageUsableAsync(It.IsAny<Uri>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(false);

        // Act
        var (_, report) = await Run(ById());

        // Assert
        report.Should().Contain("Weak");
        report.Should().Contain("no longer serves an image");
    }

    [Fact(DisplayName =
        "With --skip-thumbnails no stored image is downloaded, because the weak signal is optional and costs a " +
        "request per episode.")]
    public async Task skip_thumbnails_downloads_nothing()
    {
        // Arrange
        var youTubeId = _fixture.CreateYouTubeId();
        GivenEpisodes(_fixture.CreateStoredEpisode(_podcast, e =>
        {
            EpisodeServicePresence.SetYouTubeIdentity(e, youTubeId);
            EpisodeServicePresence.Upsert(e, ServiceKeys.YouTube, _fixture.DefaultYouTubeUrl(youTubeId),
                _fixture.DefaultYouTubeImage(youTubeId));
        }));

        // Act
        await Run(ById(r => r.SkipThumbnails = true));

        // Assert
        _mocker.GetMock<IYouTubeThumbnailResolver>().Verify(
            r => r.IsStoredImageUsableAsync(It.IsAny<Uri>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact(DisplayName =
        "A podcast name that matches nothing exits 2 and reads no episodes, because the report must not guess " +
        "which series was meant.")]
    public async Task unresolved_podcast_exits_without_reading_episodes()
    {
        // Arrange
        _mocker.GetMock<IPodcastRepository>()
            .Setup(r => r.GetAllBy(It.IsAny<Expression<Func<Podcast, bool>>>()))
            .Returns(AsyncEnumerable.Empty<Podcast>());
        var request = new RemovedContentReportRequest { Podcast = _fixture.CreateTitle() };

        // Act
        var (exit, report) = await Run(request);

        // Assert
        exit.Should().Be(RemovedContentReportProcessor.ExitPodcastNotResolved);
        report.Should().Contain("No podcast");
        _mocker.GetMock<IEpisodeRepository>().Verify(
            r => r.GetByPodcastId(It.IsAny<Guid>(), It.IsAny<Expression<Func<Episode, bool>>>()), Times.Never);
    }

    [Fact(DisplayName =
        "A podcast name matching two podcasts exits 2 and lists them, because only an exact id removes the doubt.")]
    public async Task ambiguous_podcast_lists_matches_and_exits()
    {
        // Arrange
        var other = _fixture.CreatePodcast();
        _mocker.GetMock<IPodcastRepository>()
            .Setup(r => r.GetAllBy(It.IsAny<Expression<Func<Podcast, bool>>>()))
            .Returns(new[] { _podcast, other }.ToAsyncEnumerable());
        var request = new RemovedContentReportRequest { Podcast = _podcast.Name };

        // Act
        var (exit, report) = await Run(request);

        // Assert
        exit.Should().Be(RemovedContentReportProcessor.ExitPodcastNotResolved);
        report.Should().Contain(_podcast.Id.ToString()).And.Contain(other.Id.ToString());
    }

    [Fact(DisplayName =
        "An episode whose stored YouTube id is gone but whose YouTube link still plays is not LikelyRemoved, " +
        "because both ids are asked when they differ.")]
    public async Task drifted_episode_with_a_playing_link_is_not_likely_removed()
    {
        // Arrange
        var episode = _fixture.CreateStoredEpisodeWithYouTubeOnly(_podcast);
        var storedId = EpisodeServicePresence.YouTubeEpisodeId(episode)!;
        var linkedId = _fixture.CreateYouTubeId();
        EpisodeServicePresence.Upsert(episode, ServiceKeys.YouTube, _fixture.DefaultYouTubeUrl(linkedId), null);
        GivenEpisodes(episode);
        GivenOnlyAvailable(linkedId);

        // Act
        var (_, report) = await Run(ById());

        // Assert
        _askedIds.Should().BeEquivalentTo([storedId, linkedId]);
        report.Should().NotContain("[LikelyRemoved");
    }

    [Fact(DisplayName =
        "A catalogue item whose stored YouTube id is gone but whose YouTube link still plays is not " +
        "LikelyRemoved, because both ids are asked when they differ.")]
    public async Task drifted_catalogue_item_with_a_playing_link_is_not_likely_removed()
    {
        // Arrange
        var show = new TvShow(_fixture.CreateTitle());
        var storedId = _fixture.CreateYouTubeId();
        var linkedId = _fixture.CreateYouTubeId();
        _mocker.GetMock<ITvShowRepository>().Setup(r => r.GetTvShow(show.Id)).ReturnsAsync(show);
        _mocker.GetMock<ITvShowEpisodeRepository>().Setup(r => r.GetByTvShowId(show.Id)).Returns(new[]
        {
            new TvShowEpisode(_fixture.CreateTitle())
            {
                TvShowId = show.Id,
                YouTubeId = storedId,
                Services = new Dictionary<string, ServiceLink>
                {
                    [ServiceKeys.YouTube] = new() { Url = _fixture.DefaultYouTubeUrl(linkedId) }
                }
            }
        }.ToAsyncEnumerable());
        GivenOnlyAvailable(linkedId);

        // Act
        var (_, report) = await Run(new RemovedContentReportRequest { Type = "tv-show", Id = show.Id });

        // Assert
        _askedIds.Should().BeEquivalentTo([storedId, linkedId]);
        report.Should().NotContain("[LikelyRemoved");
    }

    private static Episode EpisodeWithImage(DomainTestFixture fixture, Podcast podcast) =>
        fixture.CreateStoredEpisode(podcast, e =>
        {
            var id = fixture.CreateYouTubeId();
            EpisodeServicePresence.SetYouTubeIdentity(e, id);
            EpisodeServicePresence.Upsert(e, ServiceKeys.YouTube, fixture.DefaultYouTubeUrl(id), fixture.DefaultYouTubeImage(id));
        });

    [Fact(DisplayName =
        "At most --max-thumbnail-probes stored images are downloaded and the rest are not checked, because the " +
        "weak signal must not stretch a run over hundreds of slow CDN responses.")]
    public async Task thumbnail_probes_are_capped()
    {
        // Arrange
        GivenEpisodes(EpisodeWithImage(_fixture, _podcast), EpisodeWithImage(_fixture, _podcast), EpisodeWithImage(_fixture, _podcast));
        _mocker.GetMock<IYouTubeThumbnailResolver>()
            .Setup(r => r.IsStoredImageUsableAsync(It.IsAny<Uri>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);

        // Act
        await Run(ById(r => r.MaxThumbnailProbes = 2));

        // Assert
        _mocker.GetMock<IYouTubeThumbnailResolver>().Verify(
            r => r.IsStoredImageUsableAsync(It.IsAny<Uri>(), It.IsAny<CancellationToken>()), Times.Exactly(2));
    }

    [Fact(DisplayName =
        "An episode with a YouTube link but no stored YouTube id is LikelyRemoved when the linked video is gone, " +
        "because the link was checked and is not also listed as unchecked.")]
    public async Task linked_video_alone_is_checked_once()
    {
        // Arrange
        var linkedId = _fixture.CreateYouTubeId();
        var episode = _fixture.CreateStoredEpisode(_podcast,
            e => EpisodeServicePresence.Upsert(e, ServiceKeys.YouTube, _fixture.DefaultYouTubeUrl(linkedId), null));
        episode.Ids = null;
        episode.Services = new Dictionary<string, ServiceLink>(StringComparer.Ordinal)
        {
            [ServiceKeys.YouTube] = episode.Services![ServiceKeys.YouTube]
        };
        GivenEpisodes(episode);
        GivenOnlyAvailable(_fixture.CreateYouTubeId());

        // Act
        var (_, report) = await Run(ById());

        // Assert
        _askedIds.Should().BeEquivalentTo([linkedId]);
        report.Should().Contain("[LikelyRemoved");
    }
}
