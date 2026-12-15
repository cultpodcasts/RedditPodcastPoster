using System.Linq.Expressions;
using FluentAssertions;
using Moq;
using Moq.AutoMock;
using Api.Models;
using Api.Services.Discovery;
using RedditPodcastPoster.EntitySearchIndexer.Models;
using RedditPodcastPoster.EntitySearchIndexer.Services;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.Models.Catalogue;
using RedditPodcastPoster.Models.Discovery;
using RedditPodcastPoster.Models.Films;
using RedditPodcastPoster.Models.News;
using RedditPodcastPoster.Models.StagedSubmissions;
using RedditPodcastPoster.Models.TvShows;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using RedditPodcastPoster.PodcastServices.Abstractions.Models;
using RedditPodcastPoster.Search.Models;
using RedditPodcastPoster.UrlSubmission.Categorisation;
using RedditPodcastPoster.UrlSubmission.Models;
using RedditPodcastPoster.UrlSubmission.Staging;
using RedditPodcastPoster.UrlSubmission.Submitters;
using Xunit;
using Episode = RedditPodcastPoster.Models.Episodes.Episode;
using Podcast = RedditPodcastPoster.Models.Podcasts.Podcast;

namespace FunctionHost.Tests.Api.Services.Discovery;

/// <summary>
/// S9 slice C (#1803): with <c>submitStaging</c> on, a discovery result whose staging takes the Immediate branch (empty
/// plan, no gate: an enrich, an already-exists or a removed podcast) is recorded and indexed exactly as the flag-off
/// ingest does: same <c>PodcastId</c> (the parent id for a news report / TV show episode) and a direct search index of
/// a news report / TV episode. All ids and names are synthetic.
/// </summary>
public class DiscoveryImmediateBranchRules
{
    private readonly DomainTestFixture _fixture = new();
    private readonly AutoMocker _mocker = new();
    private IReadOnlyList<DiscoveryResult> _results = [];
    private readonly List<Guid> _indexedEpisodeIds = [];
    private readonly List<EpisodeSearchRecord> _uploaded = [];

    public DiscoveryImmediateBranchRules()
    {
        _mocker.GetMock<IDiscoveryResultsService>()
            .Setup(s => s.TryClaimForProcessing(It.IsAny<Guid[]>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([]);
        _mocker.GetMock<IDiscoveryResultsService>()
            .Setup(s => s.GetDiscoveryResult(It.IsAny<DiscoverySubmitRequest>()))
            .ReturnsAsync(() => _results);
        _mocker.GetMock<IEpisodeSearchIndexerService>()
            .Setup(s => s.IndexEpisodes(It.IsAny<IEnumerable<Guid>>(), It.IsAny<CancellationToken>()))
            .Callback((IEnumerable<Guid> ids, CancellationToken _) => _indexedEpisodeIds.AddRange(ids))
            .ReturnsAsync(new EntitySearchIndexerResponse());
        _mocker.GetMock<IPlayableSearchDocumentSwap>()
            .Setup(s => s.UploadAsync(It.IsAny<IReadOnlyList<EpisodeSearchRecord>>(), It.IsAny<CancellationToken>()))
            .Callback((IReadOnlyList<EpisodeSearchRecord> docs, CancellationToken _) => _uploaded.AddRange(docs))
            .ReturnsAsync(true);
        _mocker.GetMock<IPodcastRepository>()
            .Setup(r => r.GetAllBy(It.IsAny<Expression<Func<Podcast, bool>>>()))
            .Returns(Items<Podcast>());
        _mocker.GetMock<IEpisodeRepository>()
            .Setup(r => r.GetAllBy(It.IsAny<Expression<Func<Episode, bool>>>()))
            .Returns(Items<Episode>());
    }

    private static async IAsyncEnumerable<T> Items<T>(params T[] items)
    {
        foreach (var item in items)
        {
            yield return item;
        }

        await Task.CompletedTask;
    }

    private DiscoverySubmitRequest ArrangeOneResult()
    {
        var result = new DiscoveryResult
        {
            Id = _fixture.CreateGuid(),
            Urls = new DiscoveryResultUrls { Spotify = new Uri("https://open.spotify.com/episode/synthetic1") }
        };
        _results = [result];
        return new DiscoverySubmitRequest
        {
            DiscoveryResultsDocumentIds = [_fixture.CreateGuid()],
            ResultIds = [result.Id],
            StagingSubmitter = new StagedSubmissionSubmitter { Subject = "synthetic|curator", Permission = "curate" }
        };
    }

    private void StageReturnsImmediate(SubmitResult immediate) =>
        _mocker.GetMock<IStagedSubmissionService>()
            .Setup(s => s.StageDiscovery(It.IsAny<Guid>(), It.IsAny<IReadOnlyList<Uri>>(),
                It.IsAny<StagedSubmissionSubmitter>(), It.IsAny<IndexingContext>(), It.IsAny<SubmitOptions>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(StageOutcome.Immediate(immediate));

    [Fact(DisplayName =
        "With submitStaging on, an Immediate discovery result stored as a podcast episode records the episode and podcast ids with no content kind and is indexed through the podcast-episode indexer, as the flag-off ingest does.")]
    public async Task immediate_podcast_episode_records_ids_and_is_indexed_as_an_episode()
    {
        // Arrange
        var request = ArrangeOneResult();
        var podcast = _fixture.CreatePodcast();
        var episode = _fixture.CreateStoredEpisode(podcast);
        StageReturnsImmediate(new SubmitResult(SubmitResultState.Enriched, SubmitResultState.None, Episode: episode));
        var sut = _mocker.CreateDiscoveryCurationSubmitService(staging: true);

        // Act
        var result = await sut.SubmitAsync(request, CancellationToken.None);

        // Assert
        var outcome = result.Outcome!.Results.Should().ContainSingle().Subject;
        outcome.EpisodeId.Should().Be(episode.Id);
        outcome.PodcastId.Should().Be(podcast.Id);
        outcome.ContentKind.Should().BeNull();
        _indexedEpisodeIds.Should().Equal(episode.Id);
        _uploaded.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "With submitStaging on, an Immediate discovery result stored as a TV show episode records the show id as its parent and is indexed straight away as a TV show episode document, as the flag-off ingest does.")]
    public async Task immediate_tv_show_episode_records_parent_and_is_indexed_directly()
    {
        // Arrange
        var request = ArrangeOneResult();
        var show = new TvShow(_fixture.CreateTitle());
        var transient = new CatalogueIndexingSource().ToTransientPodcast(show);
        var episode = _fixture.CreateEpisode();
        StageReturnsImmediate(new SubmitResult(SubmitResultState.Enriched, SubmitResultState.None,
            ContentKind: SubmitClassification.TvShowEpisode, PlayableId: episode.Id,
            CatalogueSearchSource: new CatalogueSearchSource(transient, episode, CatalogueParentKind.TvShow)));
        var sut = _mocker.CreateDiscoveryCurationSubmitService(staging: true);

        // Act
        var result = await sut.SubmitAsync(request, CancellationToken.None);

        // Assert
        var outcome = result.Outcome!.Results.Should().ContainSingle().Subject;
        outcome.EpisodeId.Should().Be(episode.Id);
        outcome.PodcastId.Should().Be(show.Id);
        outcome.ContentKind.Should().Be(SubmitClassification.TvShowEpisode);
        _uploaded.Should().ContainSingle().Which.ContentKind.Should().Be(SearchContentKind.TvShowEpisode);
        _indexedEpisodeIds.Should().NotContain(episode.Id);
    }

    [Fact(DisplayName =
        "With submitStaging on, an Immediate discovery result stored as a news report records the organisation id as its parent and is indexed straight away as a news report document, as the flag-off ingest does.")]
    public async Task immediate_news_report_records_parent_and_is_indexed_directly()
    {
        // Arrange
        var request = ArrangeOneResult();
        var organisation = new NewsOrganisation(_fixture.CreateTitle());
        var transient = new CatalogueIndexingSource().ToTransientPodcast(organisation);
        var episode = _fixture.CreateEpisode();
        StageReturnsImmediate(new SubmitResult(SubmitResultState.Created, SubmitResultState.None,
            ContentKind: SubmitClassification.NewsReport, PlayableId: episode.Id,
            CatalogueSearchSource: new CatalogueSearchSource(transient, episode, CatalogueParentKind.NewsOrganisation)));
        var sut = _mocker.CreateDiscoveryCurationSubmitService(staging: true);

        // Act
        var result = await sut.SubmitAsync(request, CancellationToken.None);

        // Assert
        var outcome = result.Outcome!.Results.Should().ContainSingle().Subject;
        outcome.EpisodeId.Should().Be(episode.Id);
        outcome.PodcastId.Should().Be(organisation.Id);
        outcome.ContentKind.Should().Be(SubmitClassification.NewsReport);
        _uploaded.Should().ContainSingle().Which.ContentKind.Should().Be(SearchContentKind.NewsReport);
        _indexedEpisodeIds.Should().NotContain(episode.Id);
    }

    [Fact(DisplayName =
        "With submitStaging on, an Immediate discovery result stored as a film has no parent id, keeps its Film content kind and is indexed straight away as a Film document, not through the podcast-episode indexer, as the flag-off ingest does.")]
    public async Task immediate_film_has_no_parent_and_is_indexed_directly()
    {
        // Arrange
        var request = ArrangeOneResult();
        var film = new Film("Synthetic Film " + _fixture.CreateTitle()) { Id = _fixture.CreateGuid() };
        StageReturnsImmediate(new SubmitResult(SubmitResultState.Created, SubmitResultState.None,
            ContentKind: SubmitClassification.Film, PlayableId: film.Id, FilmSearchSource: film));
        var sut = _mocker.CreateDiscoveryCurationSubmitService(staging: true);

        // Act
        var result = await sut.SubmitAsync(request, CancellationToken.None);

        // Assert
        var outcome = result.Outcome!.Results.Should().ContainSingle().Subject;
        outcome.EpisodeId.Should().Be(film.Id);
        outcome.PodcastId.Should().BeNull();
        outcome.ContentKind.Should().Be(SubmitClassification.Film);
        var uploaded = _uploaded.Should().ContainSingle().Subject;
        uploaded.Id.Should().Be(film.Id.ToString());
        uploaded.ContentKind.Should().Be(SearchContentKind.Film);
        _indexedEpisodeIds.Should().NotContain(film.Id);
    }

    [Fact(DisplayName =
        "With submitStaging off, a discovery result stored as a news report is recorded with its organisation id and indexed directly, unchanged by the Immediate-branch fix.")]
    public async Task flag_off_news_report_is_unchanged()
    {
        // Arrange
        var request = ArrangeOneResult();
        var organisation = new NewsOrganisation(_fixture.CreateTitle());
        var transient = new CatalogueIndexingSource().ToTransientPodcast(organisation);
        var episode = _fixture.CreateEpisode();
        _mocker.GetMock<IDiscoveryUrlSubmitter>()
            .Setup(s => s.Submit(It.IsAny<DiscoveryResult>(), It.IsAny<IndexingContext>(), It.IsAny<SubmitOptions>()))
            .ReturnsAsync(new DiscoverySubmitResult(DiscoverySubmitResultState.CreatedEpisode,
                ContentKind: SubmitClassification.NewsReport, PlayableId: episode.Id, ParentId: organisation.Id,
                CatalogueSearchSource: new CatalogueSearchSource(transient, episode,
                    CatalogueParentKind.NewsOrganisation)));
        var sut = _mocker.CreateDiscoveryCurationSubmitService(staging: false);

        // Act
        var result = await sut.SubmitAsync(request, CancellationToken.None);

        // Assert
        var outcome = result.Outcome!.Results.Should().ContainSingle().Subject;
        outcome.EpisodeId.Should().Be(episode.Id);
        outcome.PodcastId.Should().Be(organisation.Id);
        outcome.ContentKind.Should().Be(SubmitClassification.NewsReport);
        outcome.Message.Should().Be(nameof(DiscoverySubmitResultState.CreatedEpisode));
        _uploaded.Should().ContainSingle();
        _mocker.GetMock<IStagedSubmissionService>().Verify(s => s.StageDiscovery(
            It.IsAny<Guid>(), It.IsAny<IReadOnlyList<Uri>>(), It.IsAny<StagedSubmissionSubmitter>(),
            It.IsAny<IndexingContext>(), It.IsAny<SubmitOptions>(), It.IsAny<CancellationToken>()), Times.Never);
    }
}
