using System.Linq.Expressions;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using Moq.AutoMock;
using Api.Models;
using Api.Services.Episodes;
using RedditPodcastPoster.EntitySearchIndexer.D1Search;
using RedditPodcastPoster.EntitySearchIndexer.Services;
using RedditPodcastPoster.Episodes.TestSupport.Fakes;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.Models.ContentKinds;
using RedditPodcastPoster.Models.Episodes;
using RedditPodcastPoster.Models.News;
using RedditPodcastPoster.Models.Podcasts;
using RedditPodcastPoster.Models.Services;
using RedditPodcastPoster.Models.TvShows;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using RedditPodcastPoster.PodcastServices.Updaters;
using RedditPodcastPoster.Search.Models;
using RedditPodcastPoster.Cloudflare.Models;
using RedditPodcastPoster.UrlShortening.Services;
using RedditPodcastPoster.UrlSubmission.Categorisation;
using RedditPodcastPoster.UrlSubmission.Models;
using RedditPodcastPoster.UrlSubmission.Services;
using Xunit;

namespace FunctionHost.Tests.Api.Services.Episodes;

public class YouTubeAlternateAttachServiceRules
{
    private readonly DomainTestFixture _fixture = new();
    private readonly AutoMocker _mocker = new();
    private readonly InMemoryPodcastRepository _podcasts = new();
    private readonly InMemoryEpisodeRepository _episodes = new();
    private readonly List<IReadOnlyList<EpisodeSearchRecord>> _uploads = [];
    private readonly List<Guid> _searchDeletes = [];
    private bool _searchUploadSucceeds = true;
    private bool _searchDeleteSucceeds = true;
    private NewsReport? _news;
    private string _newsEtag = "1";
    private int _newsReplaces;
    private bool _failNextNewsReplace;
    private TvShowEpisode? _tv;
    private string _tvEtag = "1";
    private int _tvReplaces;
    private bool _failNextTvReplace;

    public YouTubeAlternateAttachServiceRules()
    {
        _mocker.Use<IPodcastRepository>(_podcasts);
        _mocker.Use<IEpisodeRepository>(_episodes);
        _mocker.Use(NullLogger<YouTubeAlternateAttachService>.Instance);
        _mocker.GetMock<IEpisodeServiceMaterialiser>()
            .Setup(m => m.MaterialiseAsync(It.IsAny<PodcastBase>(), It.IsAny<Episode>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        _mocker.GetMock<IPlayableSearchDocumentSwap>()
            .Setup(s => s.UploadAsync(It.IsAny<IReadOnlyList<EpisodeSearchRecord>>(), It.IsAny<CancellationToken>()))
            .Callback<IReadOnlyList<EpisodeSearchRecord>, CancellationToken>((docs, _) => _uploads.Add(docs.ToList()))
            .ReturnsAsync(() => _searchUploadSucceeds);
        _mocker.GetMock<IPlayableSearchDocumentSwap>()
            .Setup(s => s.DeleteAsync(It.IsAny<IReadOnlyList<Guid>>(), It.IsAny<CancellationToken>()))
            .Callback<IReadOnlyList<Guid>, CancellationToken>((ids, _) => _searchDeletes.AddRange(ids))
            .ReturnsAsync(() => _searchDeleteSucceeds);
        _mocker.GetMock<IShortnerService>()
            .Setup(s => s.Redirect(It.IsAny<PodcastEpisode>(), It.IsAny<string>()))
            .ReturnsAsync(new WriteResult(true));

        _mocker.GetMock<INewsReportRepository>()
            .Setup(r => r.GetBy(It.IsAny<Expression<Func<NewsReport, bool>>>()))
            .ReturnsAsync((Expression<Func<NewsReport, bool>> predicate) =>
                _news is not null && predicate.Compile()(_news) ? _news : null);
        _mocker.GetMock<INewsReportRepository>()
            .Setup(r => r.GetNewsReportWithETag(It.IsAny<Guid>(), It.IsAny<Guid>()))
            .ReturnsAsync((Guid organisationId, Guid id) =>
                _news is { } report && report.Id == id && report.NewsOrganisationId == organisationId
                    ? new ETagged<NewsReport>(CloneNews(report), _newsEtag)
                    : null);
        _mocker.GetMock<INewsReportRepository>()
            .Setup(r => r.TryReplace(It.IsAny<NewsReport>(), It.IsAny<string>()))
            .ReturnsAsync((NewsReport report, string etag) =>
            {
                _newsReplaces++;
                if (_failNextNewsReplace)
                {
                    _failNextNewsReplace = false;
                    return false;
                }

                _news = CloneNews(report);
                _newsEtag = (int.Parse(_newsEtag) + 1).ToString();
                return true;
            });

        _mocker.GetMock<ITvShowEpisodeRepository>()
            .Setup(r => r.GetBy(It.IsAny<Expression<Func<TvShowEpisode, bool>>>()))
            .ReturnsAsync((Expression<Func<TvShowEpisode, bool>> predicate) =>
                _tv is not null && predicate.Compile()(_tv) ? _tv : null);
        _mocker.GetMock<ITvShowEpisodeRepository>()
            .Setup(r => r.GetTvShowEpisodeWithETag(It.IsAny<Guid>(), It.IsAny<Guid>()))
            .ReturnsAsync((Guid showId, Guid id) =>
                _tv is { } episode && episode.Id == id && episode.TvShowId == showId
                    ? new ETagged<TvShowEpisode>(CloneTv(episode), _tvEtag)
                    : null);
        _mocker.GetMock<ITvShowEpisodeRepository>()
            .Setup(r => r.TryReplace(It.IsAny<TvShowEpisode>(), It.IsAny<string>()))
            .ReturnsAsync((TvShowEpisode episode, string etag) =>
            {
                _tvReplaces++;
                if (_failNextTvReplace)
                {
                    _failNextTvReplace = false;
                    return false;
                }

                _tv = CloneTv(episode);
                _tvEtag = (int.Parse(_tvEtag) + 1).ToString();
                return true;
            });
    }

    private static NewsReport CloneNews(NewsReport report) =>
        System.Text.Json.JsonSerializer.Deserialize<NewsReport>(System.Text.Json.JsonSerializer.Serialize(report))!;

    private static TvShowEpisode CloneTv(TvShowEpisode episode) =>
        System.Text.Json.JsonSerializer.Deserialize<TvShowEpisode>(System.Text.Json.JsonSerializer.Serialize(episode))!;

    private (Podcast Podcast, Episode Episode) SeedSource(Action<Episode>? configure = null)
    {
        var podcast = _fixture.CreatePodcast();
        var episode = _fixture.CreateStoredEpisodeWithYouTubeOnly(podcast);
        configure?.Invoke(episode);
        _podcasts.Seed(podcast);
        _episodes.Seed(episode);
        return (podcast, episode);
    }

    private static Dictionary<string, ServiceLink> OtherYouTubeServices() =>
        new()
        {
            [ServiceKeys.YouTube] = new() { Url = new Uri("https://www.youtube.com/watch?v=VCRf_qazO9s") }
        };

    private NewsReport SeedNews(Action<NewsReport>? configure = null)
    {
        var report = new NewsReport(_fixture.CreateTitle())
        {
            Id = _fixture.CreateGuid(),
            NewsOrganisationId = _fixture.CreateGuid(),
            NewsOrganisationName = _fixture.CreateTitle()
        };
        report.YouTubeId = "VCRf_qazO9s";
        report.Services = OtherYouTubeServices();
        configure?.Invoke(report);
        _news = report;
        return report;
    }

    private TvShowEpisode SeedTv(Action<TvShowEpisode>? configure = null)
    {
        var episode = new TvShowEpisode(_fixture.CreateTitle())
        {
            Id = _fixture.CreateGuid(),
            TvShowId = _fixture.CreateGuid(),
            TvShowName = _fixture.CreateTitle()
        };
        episode.YouTubeId = "VCRf_qazO9s";
        episode.Services = OtherYouTubeServices();
        configure?.Invoke(episode);
        _tv = episode;
        return episode;
    }

    private Task<EpisodeYouTubeAlternateAttachResult> Attach(Guid podcastId, Guid episodeId, ContentKind kind, Guid targetId) =>
        _mocker.CreateInstance<YouTubeAlternateAttachService>().AttachAsync(
            new EpisodeYouTubeAlternateAttachCommand(
                podcastId, episodeId, new EpisodeYouTubeAlternateAttachRequest(kind, targetId)),
            CancellationToken.None);

    [Fact(DisplayName =
        "Attaching a YouTube episode to a news report, TV episode or another podcast episode adds the upload as an additional YouTube link, pushes search, and deletes the source row (RPP #1411).")]
    public async Task attach_to_news_tv_and_episode_adds_the_alternate_and_retires_the_source()
    {
        // Arrange
        var (podcast, episode) = SeedSource();
        var news = SeedNews();
        var youTubeId = EpisodeServicePresence.YouTubeEpisodeId(episode)!;

        // Act
        var newsResult = await Attach(podcast.Id, episode.Id, ContentKind.NewsReport, news.Id);

        // Assert
        newsResult.Status.Should().Be(EpisodeYouTubeAlternateAttachStatus.Accepted);
        _news!.AdditionalYouTube.Should().ContainSingle().Which.YouTubeId.Should().Be(youTubeId);
        try
        {
            _ = _episodes.GetStored(episode.Id);
            throw new Exception("source episode should have been deleted");
        }
        catch (KeyNotFoundException)
        {
        }

        var (podcast2, episode2) = SeedSource();
        var tv = SeedTv();
        var tvResult = await Attach(podcast2.Id, episode2.Id, ContentKind.TvShowEpisode, tv.Id);
        tvResult.Status.Should().Be(EpisodeYouTubeAlternateAttachStatus.Accepted);
        _tv!.AdditionalYouTube.Should().ContainSingle();
        _tvReplaces.Should().BeGreaterThan(0);

        var (sourcePodcast, sourceEpisode) = SeedSource();
        var targetPodcast = _fixture.CreatePodcast();
        var target = _fixture.CreateStoredEpisodeWithYouTubeOnly(targetPodcast);
        _podcasts.Seed(targetPodcast);
        _episodes.Seed(target);
        var episodeResult = await Attach(sourcePodcast.Id, sourceEpisode.Id, ContentKind.Episode, target.Id);
        episodeResult.Status.Should().Be(EpisodeYouTubeAlternateAttachStatus.Accepted);
        _episodes.GetStored(target.Id).AdditionalYouTube.Should().ContainSingle();
        _episodes.Replaces.Should().NotBeEmpty();
    }

    [Fact(DisplayName =
        "Attaching is a conflict naming the holder when the episode's YouTube id already belongs to another item (RPP #1411).")]
    public async Task attach_is_conflict_when_another_item_holds_the_youtube_id()
    {
        // Arrange
        var (podcast, episode) = SeedSource();
        var news = SeedNews();
        var holderId = _fixture.CreateGuid();
        var youTubeId = EpisodeServicePresence.YouTubeEpisodeId(episode)!;
        _mocker.GetMock<IUrlMembershipLookup>()
            .Setup(lookup => lookup.FindYouTubeHolderExcluding(
                youTubeId,
                It.IsAny<IReadOnlyCollection<Guid>>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new CatalogueServiceUrlOwner("Film", null, holderId));

        // Act
        var result = await Attach(podcast.Id, episode.Id, ContentKind.NewsReport, news.Id);

        // Assert
        result.Status.Should().Be(EpisodeYouTubeAlternateAttachStatus.Conflict);
        result.Error.Should().Contain(youTubeId);
        result.Error.Should().Contain("Film");
        result.Error.Should().Contain(holderId.ToString());
        _newsReplaces.Should().Be(0);
        _episodes.GetStored(episode.Id).Should().NotBeNull();
    }

    [Fact(DisplayName =
        "Attaching to a TV episode retries the ETag replace when the first attempt conflicts, and accepts once the replace succeeds (RPP #1411).")]
    public async Task attach_to_tv_retries_etag_conflict()
    {
        // Arrange
        var (podcast, episode) = SeedSource();
        var tv = SeedTv();
        _failNextTvReplace = true;

        // Act
        var result = await Attach(podcast.Id, episode.Id, ContentKind.TvShowEpisode, tv.Id);

        // Assert
        result.Status.Should().Be(EpisodeYouTubeAlternateAttachStatus.Accepted);
        _tvReplaces.Should().Be(2);
        _tv!.AdditionalYouTube.Should().ContainSingle();
    }

    [Fact(DisplayName =
        "Attaching a held-for-approval source, a removed target, or the episode to itself is a bad request and writes nothing (RPP #1411).")]
    public async Task attach_refuses_held_source_removed_target_and_self_target()
    {
        // Arrange
        var (podcast, held) = SeedSource();
        held.ApprovalStatus = ApprovalStatus.AwaitingApproval;
        _episodes.Seed(held);
        var news = SeedNews();

        // Act
        var heldResult = await Attach(podcast.Id, held.Id, ContentKind.NewsReport, news.Id);

        var (podcast2, episode2) = SeedSource();
        var removedNews = SeedNews(r => r.Removed = true);
        var removedResult = await Attach(podcast2.Id, episode2.Id, ContentKind.NewsReport, removedNews.Id);

        var selfResult = await Attach(podcast2.Id, episode2.Id, ContentKind.Episode, episode2.Id);

        // Assert
        heldResult.Status.Should().Be(EpisodeYouTubeAlternateAttachStatus.BadRequest);
        heldResult.Error.Should().Contain("held for approval");
        removedResult.Status.Should().Be(EpisodeYouTubeAlternateAttachStatus.BadRequest);
        removedResult.Error.Should().Contain("removed");
        selfResult.Status.Should().Be(EpisodeYouTubeAlternateAttachStatus.BadRequest);
        selfResult.Error.Should().Contain("itself");
        _newsReplaces.Should().Be(0);
    }

    [Fact(DisplayName =
        "Attaching an episode to a news report deletes the episode's D1 document and upserts the target's, because a hard-deleted episode leaves the change feed no signal and its D1 row would otherwise outlive it until the weekly reconcile (#1875).")]
    public async Task attach_deletes_the_episode_d1_document_and_upserts_the_target()
    {
        // Arrange
        var (podcast, episode) = SeedSource();
        var news = SeedNews();
        var upserted = new List<D1SearchDocument>();
        var deleted = new List<string>();
        _mocker.GetMock<ID1SearchSyncClient>()
            .Setup(c => c.UpsertDocuments(It.IsAny<IReadOnlyCollection<D1SearchDocument>>(), It.IsAny<CancellationToken>()))
            .Callback<IReadOnlyCollection<D1SearchDocument>, CancellationToken>((docs, _) => upserted.AddRange(docs))
            .ReturnsAsync(D1SearchSyncResult.Empty);
        _mocker.GetMock<ID1SearchSyncClient>()
            .Setup(c => c.DeleteDocuments(It.IsAny<IReadOnlyCollection<string>>(), It.IsAny<CancellationToken>()))
            .Callback<IReadOnlyCollection<string>, CancellationToken>((ids, _) => deleted.AddRange(ids))
            .ReturnsAsync(D1SearchSyncResult.Empty);

        // Act
        var result = await Attach(podcast.Id, episode.Id, ContentKind.NewsReport, news.Id);

        // Assert
        result.Status.Should().Be(EpisodeYouTubeAlternateAttachStatus.Accepted);
        deleted.Should().ContainSingle().Which.Should().Be(episode.Id.ToString());
        upserted.Should().ContainSingle().Which.Id.Should().Be(news.Id.ToString());
    }

    [Theory(DisplayName =
        "A D1 sync failure (a failed result or a thrown exception) does not fail an episode attach: it stays Accepted and the source row is still deleted (#1875).")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task d1_failure_does_not_fail_the_attach(bool throws)
    {
        // Arrange
        var (podcast, episode) = SeedSource();
        var news = SeedNews();
        var failed = new D1SearchSyncResult(0, 0,
            [new D1SearchSyncFailure(episode.Id.ToString(), D1SearchSyncOperation.Delete, 1, "HTTP 503", DateTime.UtcNow)]);
        var client = _mocker.GetMock<ID1SearchSyncClient>();
        var upsert = client.Setup(c => c.UpsertDocuments(
            It.IsAny<IReadOnlyCollection<D1SearchDocument>>(), It.IsAny<CancellationToken>()));
        var delete = client.Setup(c => c.DeleteDocuments(
            It.IsAny<IReadOnlyCollection<string>>(), It.IsAny<CancellationToken>()));
        if (throws)
        {
            upsert.ThrowsAsync(new HttpRequestException("D1 unreachable"));
            delete.ThrowsAsync(new HttpRequestException("D1 unreachable"));
        }
        else
        {
            upsert.ReturnsAsync(failed);
            delete.ReturnsAsync(failed);
        }

        // Act
        var result = await Attach(podcast.Id, episode.Id, ContentKind.NewsReport, news.Id);

        // Assert
        result.Status.Should().Be(EpisodeYouTubeAlternateAttachStatus.Accepted);
        var stored = () => _episodes.GetStored(episode.Id);
        stored.Should().Throw<KeyNotFoundException>();
    }

    [Fact(DisplayName =
        "When search upload fails after the target is saved, the source episode row is kept so a re-send can resume (RPP #1411).")]
    public async Task attach_keeps_the_source_row_when_search_upload_fails()
    {
        // Arrange
        var (podcast, episode) = SeedSource();
        var news = SeedNews();
        _searchUploadSucceeds = false;

        // Act
        var result = await Attach(podcast.Id, episode.Id, ContentKind.NewsReport, news.Id);

        // Assert
        result.Status.Should().Be(EpisodeYouTubeAlternateAttachStatus.Failed);
        result.FailureIndexing.Should().BeTrue();
        _news!.AdditionalYouTube.Should().ContainSingle();
        _episodes.GetStored(episode.Id).Should().NotBeNull();
        _searchDeletes.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "When the target no longer has the merged links on the post-save re-read, the source row is kept and the episode's search document is restored (RPP #1411).")]
    public async Task attach_refuses_to_delete_the_source_when_the_re_read_lost_the_links()
    {
        // Arrange
        var (podcast, episode) = SeedSource();
        var news = SeedNews();
        _mocker.GetMock<INewsReportRepository>()
            .Setup(r => r.GetBy(It.IsAny<Expression<Func<NewsReport, bool>>>()))
            .ReturnsAsync((Expression<Func<NewsReport, bool>> predicate) =>
            {
                if (_news is null || !predicate.Compile()(_news))
                {
                    return null;
                }

                if (_newsReplaces > 0)
                {
                    return new NewsReport(_news.Title)
                    {
                        Id = _news.Id,
                        NewsOrganisationId = _news.NewsOrganisationId,
                        NewsOrganisationName = _news.NewsOrganisationName
                    };
                }

                return _news;
            });

        // Act
        var result = await Attach(podcast.Id, episode.Id, ContentKind.NewsReport, news.Id);

        // Assert
        result.Status.Should().Be(EpisodeYouTubeAlternateAttachStatus.Failed);
        result.FailureIndexing.Should().BeTrue();
        _episodes.GetStored(episode.Id).Should().NotBeNull();
        _uploads.Should().HaveCountGreaterThan(1);
    }


    [Fact(DisplayName =
        "Attaching is a conflict naming the second podcast episode when the source and that episode share a YouTube id, even though the source is excluded from the uniqueness query (RPP #1411).")]
    public async Task attach_is_conflict_when_a_second_podcast_episode_holds_the_same_youtube_id()
    {
        // Arrange
        var (podcast, episode) = SeedSource();
        var otherPodcast = _fixture.CreatePodcast();
        var other = _fixture.CreateStoredEpisodeWithYouTubeOnly(otherPodcast);
        var youTubeId = EpisodeServicePresence.YouTubeEpisodeId(episode)!;
        var url = EpisodeServicePresence.TryGetUrl(episode, ServiceKeys.YouTube)!;
        other.Ids = new EpisodeIds { YouTube = youTubeId };
        other.Services = new Dictionary<string, ServiceLink>
        {
            [ServiceKeys.YouTube] = new() { Url = url }
        };
        other.Title = "Second Holder Episode";
        other.PodcastName = otherPodcast.Name;
        _episodes.Seed(other);
        var news = SeedNews();
        _mocker.Use(Options.Create(new SubmitContentTypesOptions()));
        _mocker.Use<IUrlMembershipLookup>(_mocker.CreateInstance<UrlMembershipLookup>());

        // Act
        var result = await Attach(podcast.Id, episode.Id, ContentKind.NewsReport, news.Id);

        // Assert
        result.Status.Should().Be(EpisodeYouTubeAlternateAttachStatus.Conflict);
        result.Error.Should().Contain(youTubeId);
        result.Error.Should().Contain("Episode");
        result.Error.Should().Contain(other.PodcastName);
        result.Error.Should().Contain(other.Id.ToString());
        _newsReplaces.Should().Be(0);
        _episodes.GetStored(episode.Id).Should().NotBeNull();
    }

    private static void MarkPosted(Episode episode, string tweet, string bluesky)
    {
        episode.Posted = true;
        episode.TweetPost = tweet;
        episode.BlueskyPost = bluesky;
    }

    [Fact(DisplayName =
        "Attaching a tweeted and Bluesky-posted episode as a YouTube alternate on a news report gives the report the episode's posted flag, tweet id and Bluesky post in the same write, so the report is not posted again (#1898).")]
    public async Task alternate_on_news_report_carries_the_post_state()
    {
        // Arrange
        var (podcast, episode) = SeedSource(e => MarkPosted(e, _fixture.CreateTitle(), _fixture.CreateTitle()));
        var news = SeedNews();
        var sourceState = _episodes.GetStored(episode.Id);

        // Act
        var result = await Attach(podcast.Id, episode.Id, ContentKind.NewsReport, news.Id);

        // Assert
        result.Status.Should().Be(EpisodeYouTubeAlternateAttachStatus.Accepted);
        _newsReplaces.Should().Be(1);
        _news!.Posted.Should().BeTrue();
        _news.TweetPost.Should().Be(sourceState.TweetPost);
        _news.BlueskyPost.Should().Be(sourceState.BlueskyPost);
        _news.Tweeted.Should().BeTrue();
        _news.BlueskyPosted.Should().BeTrue();
    }

    [Fact(DisplayName =
        "Attaching a tweeted and Bluesky-posted episode as a YouTube alternate on a TV episode gives the TV episode the posted flag, tweet id and Bluesky post in the same write (#1898).")]
    public async Task alternate_on_tv_episode_carries_the_post_state()
    {
        // Arrange
        var (podcast, episode) = SeedSource(e => MarkPosted(e, _fixture.CreateTitle(), _fixture.CreateTitle()));
        var tv = SeedTv();
        var sourceState = _episodes.GetStored(episode.Id);

        // Act
        var result = await Attach(podcast.Id, episode.Id, ContentKind.TvShowEpisode, tv.Id);

        // Assert
        result.Status.Should().Be(EpisodeYouTubeAlternateAttachStatus.Accepted);
        _tvReplaces.Should().Be(1);
        _tv!.Posted.Should().BeTrue();
        _tv.TweetPost.Should().Be(sourceState.TweetPost);
        _tv.BlueskyPost.Should().Be(sourceState.BlueskyPost);
    }

    [Fact(DisplayName =
        "Attaching a tweeted and Bluesky-posted episode as a YouTube alternate on another podcast episode gives that episode the posted flag, tweet id and Bluesky post in the same write (#1898).")]
    public async Task alternate_on_podcast_episode_carries_the_post_state()
    {
        // Arrange
        var (podcast, episode) = SeedSource(e => MarkPosted(e, _fixture.CreateTitle(), _fixture.CreateTitle()));
        var sourceState = _episodes.GetStored(episode.Id);
        var targetPodcast = _fixture.CreatePodcast();
        var target = _fixture.CreateStoredEpisodeWithYouTubeOnly(targetPodcast);
        _podcasts.Seed(targetPodcast);
        _episodes.Seed(target);

        // Act
        var result = await Attach(podcast.Id, episode.Id, ContentKind.Episode, target.Id);

        // Assert
        result.Status.Should().Be(EpisodeYouTubeAlternateAttachStatus.Accepted);
        var stored = _episodes.GetStored(target.Id);
        stored.Posted.Should().BeTrue();
        stored.TweetPost.Should().Be(sourceState.TweetPost);
        stored.BlueskyPost.Should().Be(sourceState.BlueskyPost);
    }

    [Fact(DisplayName =
        "An alternate attach never overwrites a target's own tweet id and Bluesky post with the episode's, and keeps the target's state (#1898).")]
    public async Task alternate_attach_keeps_the_targets_own_post_ids()
    {
        // Arrange
        var (podcast, episode) = SeedSource(e => MarkPosted(e, _fixture.CreateTitle(), _fixture.CreateTitle()));
        var ownTweet = _fixture.CreateTitle();
        var ownBluesky = _fixture.CreateTitle();
        var news = SeedNews(r =>
        {
            r.TweetPost = ownTweet;
            r.BlueskyPost = ownBluesky;
        });

        // Act
        var result = await Attach(podcast.Id, episode.Id, ContentKind.NewsReport, news.Id);

        // Assert
        result.Status.Should().Be(EpisodeYouTubeAlternateAttachStatus.Accepted);
        _news!.TweetPost.Should().Be(ownTweet);
        _news.BlueskyPost.Should().Be(ownBluesky);
    }

    [Fact(DisplayName =
        "Attaching an episode that was never posted leaves the target unflagged, so the target stays postable inside the window (#1898).")]
    public async Task alternate_attach_of_an_unposted_episode_carries_nothing()
    {
        // Arrange
        var (podcast, episode) = SeedSource();
        var news = SeedNews();

        // Act
        var result = await Attach(podcast.Id, episode.Id, ContentKind.NewsReport, news.Id);

        // Assert
        result.Status.Should().Be(EpisodeYouTubeAlternateAttachStatus.Accepted);
        _news!.Posted.Should().BeFalse();
        _news.Tweeted.Should().BeFalse();
        _news.BlueskyPosted.Should().BeFalse();
    }

    [Fact(DisplayName =
        "When the target already holds the episode's YouTube link, an alternate attach of a tweeted episode still saves the carried state before the episode row is deleted (#1898).")]
    public async Task alternate_attach_with_no_link_work_still_carries_the_post_state()
    {
        // Arrange
        var (podcast, episode) = SeedSource(e => MarkPosted(e, _fixture.CreateTitle(), _fixture.CreateTitle()));
        var episodeUrl = episode.Services![ServiceKeys.YouTube].Url!;
        var news = SeedNews(r =>
        {
            r.Services = new Dictionary<string, ServiceLink> { [ServiceKeys.YouTube] = new() { Url = episodeUrl } };
            r.YouTubeId = EpisodeServicePresence.YouTubeEpisodeId(episode);
        });

        // Act
        var result = await Attach(podcast.Id, episode.Id, ContentKind.NewsReport, news.Id);

        // Assert
        result.Status.Should().Be(EpisodeYouTubeAlternateAttachStatus.Accepted);
        _newsReplaces.Should().Be(1);
        _news!.Tweeted.Should().BeTrue();
        _news.BlueskyPosted.Should().BeTrue();
    }
}
