using System.Linq.Expressions;
using FluentAssertions;
using Microsoft.Extensions.Options;
using Moq;
using Moq.AutoMock;
using Api.Dtos.Extensions;
using Api.Models;
using Api.Services.SubmitUrl;
using RedditPodcastPoster.EntitySearchIndexer.Models;
using RedditPodcastPoster.EntitySearchIndexer.Services;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.Models.Catalogue;
using RedditPodcastPoster.Models.Films;
using RedditPodcastPoster.Models.News;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using RedditPodcastPoster.Search.Models;
using RedditPodcastPoster.PodcastServices.Abstractions.Models;
using RedditPodcastPoster.UrlSubmission.Categorisation;
using RedditPodcastPoster.UrlSubmission.Models;
using RedditPodcastPoster.UrlSubmission.Submitters;
using Xunit;
using Podcast = RedditPodcastPoster.Models.Podcasts.Podcast;

namespace FunctionHost.Tests.Api.Services;

public class SubmitUrlServiceTests
{
    private readonly DomainTestFixture _fixture = new();
    private readonly AutoMocker _mocker = new();
    private IReadOnlyList<Podcast> _storedPodcasts = [];
    private SubmitOptions? _capturedOptions;

    public SubmitUrlServiceTests()
    {
        _mocker.GetMock<IPodcastRepository>()
            .Setup(r => r.GetAllBy(It.IsAny<Expression<Func<Podcast, bool>>>()))
            .Returns((Expression<Func<Podcast, bool>> predicate) =>
                ToAsyncEnumerable(_storedPodcasts.Where(predicate.Compile())));

        _mocker.GetMock<IUrlSubmitter>()
            .Setup(s => s.Submit(
                It.IsAny<Uri>(),
                It.IsAny<IndexingContext>(),
                It.IsAny<SubmitOptions>()))
            .ReturnsAsync((Uri _, IndexingContext __, SubmitOptions options) =>
            {
                _capturedOptions = options;
                return new SubmitResult(SubmitResultState.None, SubmitResultState.None);
            });

        _mocker.GetMock<IEpisodeSearchIndexerService>()
            .Setup(s => s.IndexEpisode(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new EntitySearchIndexerResponse());
    }

    [Fact(DisplayName =
        "A URL routed to a news organisation is indexed immediately as a NewsReport search document keyed by the playable id, under the organisation's name, without the podcast-episode indexer.")]
    public async Task routed_news_report_is_indexed_immediately()
    {
        // Arrange
        var organisation = new NewsOrganisation("Synthetic News " + _fixture.CreateTitle()) { SearchTerms = "synthetic terms" };
        var transient = new CatalogueIndexingSource().ToTransientPodcast(organisation);
        var episode = _fixture.CreateEpisode();
        IReadOnlyList<EpisodeSearchRecord>? uploaded = null;
        _mocker.GetMock<IPlayableSearchDocumentSwap>()
            .Setup(s => s.UploadAsync(It.IsAny<IReadOnlyList<EpisodeSearchRecord>>(), It.IsAny<CancellationToken>()))
            .Callback((IReadOnlyList<EpisodeSearchRecord> docs, CancellationToken _) => uploaded = docs)
            .ReturnsAsync(true);
        _mocker.GetMock<IUrlSubmitter>()
            .Setup(s => s.Submit(It.IsAny<Uri>(), It.IsAny<IndexingContext>(), It.IsAny<SubmitOptions>()))
            .ReturnsAsync(new SubmitResult(
                SubmitResultState.Created,
                SubmitResultState.None,
                ContentKind: SubmitClassification.NewsReport,
                PlayableId: episode.Id,
                CatalogueSearchSource: new CatalogueSearchSource(transient, episode, CatalogueParentKind.NewsOrganisation)));
        var sut = _mocker.CreateInstance<SubmitUrlService>();

        // Act
        var result = await sut.SubmitAsync(
            new SubmitUrlRequest { Url = new Uri($"https://www.youtube.com/watch?v={_fixture.CreateYouTubeId()}") },
            CancellationToken.None);

        // Assert
        result.Status.Should().Be(SubmitUrlStatus.Ok);
        uploaded.Should().ContainSingle();
        uploaded![0].Id.Should().Be(episode.Id.ToString());
        uploaded[0].ContentKind.Should().Be(SearchContentKind.NewsReport);
        uploaded[0].SeriesName.Should().Be(organisation.Name);
        uploaded[0].PublisherSearchTerms.Should().Be("synthetic terms");
        _mocker.GetMock<IEpisodeSearchIndexerService>().Verify(
            s => s.IndexEpisode(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact(DisplayName =
        "A URL routed to a news show is indexed immediately as a NewsReport search document whose seriesName is " +
        "the owning NewsOrganisation name (never the show name), matching the pull indexer (#1644).")]
    public async Task routed_news_show_report_is_indexed_immediately_under_organisation_name()
    {
        // Arrange
        var organisation = new NewsOrganisation("Synthetic Org " + _fixture.CreateTitle())
        {
            SearchTerms = "org terms"
        };
        var show = new NewsShow("Synthetic Show " + _fixture.CreateTitle())
        {
            NewsOrganisationId = organisation.Id,
            NewsOrganisationName = organisation.Name,
            SearchTerms = "show terms"
        };
        var transient = new CatalogueIndexingSource().ToTransientPodcast(show);
        var episode = _fixture.CreateEpisode();
        IReadOnlyList<EpisodeSearchRecord>? uploaded = null;
        _mocker.GetMock<IPlayableSearchDocumentSwap>()
            .Setup(s => s.UploadAsync(It.IsAny<IReadOnlyList<EpisodeSearchRecord>>(), It.IsAny<CancellationToken>()))
            .Callback((IReadOnlyList<EpisodeSearchRecord> docs, CancellationToken _) => uploaded = docs)
            .ReturnsAsync(true);
        _mocker.GetMock<IUrlSubmitter>()
            .Setup(s => s.Submit(It.IsAny<Uri>(), It.IsAny<IndexingContext>(), It.IsAny<SubmitOptions>()))
            .ReturnsAsync(new SubmitResult(
                SubmitResultState.Created,
                SubmitResultState.None,
                ContentKind: SubmitClassification.NewsReport,
                PlayableId: episode.Id,
                CatalogueSearchSource: new CatalogueSearchSource(
                    transient, episode, CatalogueParentKind.NewsShow, SeriesName: show.NewsOrganisationName)));
        var sut = _mocker.CreateInstance<SubmitUrlService>();

        // Act
        var result = await sut.SubmitAsync(
            new SubmitUrlRequest { Url = new Uri($"https://www.youtube.com/watch?v={_fixture.CreateYouTubeId()}") },
            CancellationToken.None);

        // Assert
        result.Status.Should().Be(SubmitUrlStatus.Ok);
        uploaded.Should().ContainSingle();
        uploaded![0].Id.Should().Be(episode.Id.ToString());
        uploaded[0].ContentKind.Should().Be(SearchContentKind.NewsReport);
        uploaded[0].SeriesName.Should().Be(organisation.Name);
        uploaded[0].SeriesName.Should().NotBe(show.Name);
        uploaded[0].PublisherSearchTerms.Should().Be("show terms");
    }

    [Fact(DisplayName =
        "A saved film is indexed immediately as a Film search document keyed by the film id, without the podcast-episode indexer.")]
    public async Task film_is_indexed_immediately()
    {
        // Arrange
        var film = new Film("Synthetic Film " + _fixture.CreateTitle()) { Id = _fixture.CreateGuid() };
        IReadOnlyList<EpisodeSearchRecord>? uploaded = null;
        _mocker.GetMock<IPlayableSearchDocumentSwap>()
            .Setup(s => s.UploadAsync(It.IsAny<IReadOnlyList<EpisodeSearchRecord>>(), It.IsAny<CancellationToken>()))
            .Callback((IReadOnlyList<EpisodeSearchRecord> docs, CancellationToken _) => uploaded = docs)
            .ReturnsAsync(true);
        SetupSubmitResult(FilmResult(film));
        var sut = _mocker.CreateInstance<SubmitUrlService>();

        // Act
        var result = await sut.SubmitAsync(SyntheticRequest(), CancellationToken.None);

        // Assert
        result.Status.Should().Be(SubmitUrlStatus.Ok);
        uploaded.Should().ContainSingle();
        uploaded![0].Id.Should().Be(film.Id.ToString());
        uploaded[0].ContentKind.Should().Be(SearchContentKind.Film);
        _mocker.GetMock<IEpisodeSearchIndexerService>().Verify(
            s => s.IndexEpisode(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact(DisplayName = "A removed film is not uploaded to search on submit.")]
    public async Task removed_film_is_not_indexed()
    {
        // Arrange
        var film = new Film("Synthetic Film " + _fixture.CreateTitle()) { Id = _fixture.CreateGuid(), Removed = true };
        SetupSubmitResult(FilmResult(film));
        var sut = _mocker.CreateInstance<SubmitUrlService>();

        // Act
        var result = await sut.SubmitAsync(SyntheticRequest(), CancellationToken.None);

        // Assert
        result.Status.Should().Be(SubmitUrlStatus.Ok);
        _mocker.GetMock<IPlayableSearchDocumentSwap>().Verify(
            s => s.UploadAsync(It.IsAny<IReadOnlyList<EpisodeSearchRecord>>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Theory(DisplayName = "A failed or rejected immediate film index is logged and the submit still succeeds.")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task film_index_failure_still_ok(bool throws)
    {
        // Arrange
        var film = new Film("Synthetic Film " + _fixture.CreateTitle()) { Id = _fixture.CreateGuid() };
        var upload = _mocker.GetMock<IPlayableSearchDocumentSwap>()
            .Setup(s => s.UploadAsync(It.IsAny<IReadOnlyList<EpisodeSearchRecord>>(), It.IsAny<CancellationToken>()));
        if (throws)
        {
            upload.ThrowsAsync(new InvalidOperationException("synthetic"));
        }
        else
        {
            upload.ReturnsAsync(false);
        }

        SetupSubmitResult(FilmResult(film));
        var sut = _mocker.CreateInstance<SubmitUrlService>();

        // Act
        var result = await sut.SubmitAsync(SyntheticRequest(), CancellationToken.None);

        // Assert
        result.Status.Should().Be(SubmitUrlStatus.Ok);
        result.Result!.PlayableId.Should().Be(film.Id);
    }

    [Fact(DisplayName =
        "A created podcast episode is still indexed immediately by the episode indexer, with no playable document upload.")]
    public async Task podcast_episode_is_still_indexed_immediately()
    {
        // Arrange
        var episode = _fixture.CreateEpisode();
        SetupSubmitResult(new SubmitResult(SubmitResultState.Created, SubmitResultState.None, Episode: episode));
        var sut = _mocker.CreateInstance<SubmitUrlService>();

        // Act
        var result = await sut.SubmitAsync(SyntheticRequest(), CancellationToken.None);

        // Assert
        result.Status.Should().Be(SubmitUrlStatus.Ok);
        _mocker.GetMock<IEpisodeSearchIndexerService>().Verify(
            s => s.IndexEpisode(episode.Id, It.IsAny<CancellationToken>()), Times.Once);
        _mocker.GetMock<IPlayableSearchDocumentSwap>().Verify(
            s => s.UploadAsync(It.IsAny<IReadOnlyList<EpisodeSearchRecord>>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact(DisplayName =
        "A routed TV episode is still indexed immediately as a TvShowEpisode document.")]
    public async Task routed_tv_episode_is_still_indexed_immediately()
    {
        // Arrange
        var show = new RedditPodcastPoster.Models.TvShows.TvShow("Synthetic Show " + _fixture.CreateTitle());
        var episode = _fixture.CreateEpisode();
        IReadOnlyList<EpisodeSearchRecord>? uploaded = null;
        _mocker.GetMock<IPlayableSearchDocumentSwap>()
            .Setup(s => s.UploadAsync(It.IsAny<IReadOnlyList<EpisodeSearchRecord>>(), It.IsAny<CancellationToken>()))
            .Callback((IReadOnlyList<EpisodeSearchRecord> docs, CancellationToken _) => uploaded = docs)
            .ReturnsAsync(true);
        SetupSubmitResult(new SubmitResult(
            SubmitResultState.Created,
            SubmitResultState.None,
            ContentKind: SubmitClassification.TvShowEpisode,
            PlayableId: episode.Id,
            CatalogueSearchSource: new CatalogueSearchSource(
                new CatalogueIndexingSource().ToTransientPodcast(show), episode, CatalogueParentKind.TvShow)));
        var sut = _mocker.CreateInstance<SubmitUrlService>();

        // Act
        var result = await sut.SubmitAsync(SyntheticRequest(), CancellationToken.None);

        // Assert
        result.Status.Should().Be(SubmitUrlStatus.Ok);
        uploaded.Should().ContainSingle();
        uploaded![0].ContentKind.Should().Be(SearchContentKind.TvShowEpisode);
    }

    private void SetupSubmitResult(SubmitResult submitResult) =>
        _mocker.GetMock<IUrlSubmitter>()
            .Setup(s => s.Submit(It.IsAny<Uri>(), It.IsAny<IndexingContext>(), It.IsAny<SubmitOptions>()))
            .ReturnsAsync(submitResult);

    private static SubmitResult FilmResult(Film film) =>
        new(
            SubmitResultState.Created,
            SubmitResultState.None,
            ContentKind: SubmitClassification.Film,
            PlayableId: film.Id,
            FilmSearchSource: film);

    private SubmitUrlRequest SyntheticRequest() =>
        new() { Url = new Uri($"https://www.youtube.com/watch?v={_fixture.CreateYouTubeId()}") };

    [Fact(DisplayName =
        "A failed immediate index of a routed item is logged and the submit still succeeds.")]
    public async Task routed_index_failure_still_ok()
    {
        // Arrange
        var show = new RedditPodcastPoster.Models.TvShows.TvShow("Synthetic Show " + _fixture.CreateTitle());
        var episode = _fixture.CreateEpisode();
        _mocker.GetMock<IPlayableSearchDocumentSwap>()
            .Setup(s => s.UploadAsync(It.IsAny<IReadOnlyList<EpisodeSearchRecord>>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("synthetic"));
        _mocker.GetMock<IUrlSubmitter>()
            .Setup(s => s.Submit(It.IsAny<Uri>(), It.IsAny<IndexingContext>(), It.IsAny<SubmitOptions>()))
            .ReturnsAsync(new SubmitResult(
                SubmitResultState.Created,
                SubmitResultState.None,
                ContentKind: SubmitClassification.TvShowEpisode,
                PlayableId: episode.Id,
                CatalogueSearchSource: new CatalogueSearchSource(
                    new CatalogueIndexingSource().ToTransientPodcast(show), episode, CatalogueParentKind.TvShow)));
        var sut = _mocker.CreateInstance<SubmitUrlService>();

        // Act
        var result = await sut.SubmitAsync(
            new SubmitUrlRequest { Url = new Uri($"https://www.youtube.com/watch?v={_fixture.CreateYouTubeId()}") },
            CancellationToken.None);

        // Assert
        result.Status.Should().Be(SubmitUrlStatus.Ok);
        result.Result!.PlayableId.Should().Be(episode.Id);
    }

    [Fact(DisplayName =
        "When several podcasts share a name and submit is name-only, the API returns conflict instead of attaching to the first Cosmos row.")]
    public async Task name_only_ambiguous_returns_conflict_without_submit()
    {
        // Arrange
        var name = _fixture.CreateTitle();
        var first = _fixture.CreatePodcast(p => p.Name = name);
        var second = _fixture.CreatePodcast(p => p.Name = name);
        _storedPodcasts = [first, second];
        var request = new SubmitUrlRequest
        {
            Url = new Uri($"https://example.com/{_fixture.Create<string>()}"),
            PodcastName = name
        };
        var sut = _mocker.CreateInstance<SubmitUrlService>();

        // Act
        var result = await sut.SubmitAsync(request, CancellationToken.None);

        // Assert
        result.Status.Should().Be(SubmitUrlStatus.Conflict);
        result.AmbiguousPodcasts.Should().BeEquivalentTo([first.Id, second.Id]);
        _mocker.GetMock<IUrlSubmitter>().Verify(
            s => s.Submit(It.IsAny<Uri>(), It.IsAny<IndexingContext>(), It.IsAny<SubmitOptions>()),
            Times.Never);
    }

    [Fact(DisplayName =
        "When exactly one podcast has the submitted name, submit attaches using that podcast's id.")]
    public async Task unique_name_resolves_to_podcast_id()
    {
        // Arrange
        var name = _fixture.CreateTitle();
        var podcast = _fixture.CreatePodcast(p => p.Name = name);
        _storedPodcasts = [podcast];
        var request = new SubmitUrlRequest
        {
            Url = new Uri($"https://example.com/{_fixture.Create<string>()}"),
            PodcastName = name
        };
        var sut = _mocker.CreateInstance<SubmitUrlService>();

        // Act
        var result = await sut.SubmitAsync(request, CancellationToken.None);

        // Assert
        result.Status.Should().Be(SubmitUrlStatus.Ok);
        _capturedOptions.Should().NotBeNull();
        _capturedOptions!.PodcastId.Should().Be(podcast.Id);
        _capturedOptions.PodcastName.Should().Be(name);
    }

    [Fact(DisplayName =
        "When Cosmos has one series whose name differs only by case, name-only submit attaches that id.")]
    public async Task unique_name_case_insensitive_resolves_to_podcast_id()
    {
        // Arrange
        var storedName = _fixture.CreateTitle();
        var submittedName = FlipCasing(storedName);
        var podcast = _fixture.CreatePodcast(p => p.Name = storedName);
        _storedPodcasts = [podcast];
        var request = new SubmitUrlRequest
        {
            Url = new Uri($"https://example.com/{_fixture.Create<string>()}"),
            PodcastName = submittedName
        };
        var sut = _mocker.CreateInstance<SubmitUrlService>();

        // Act
        var result = await sut.SubmitAsync(request, CancellationToken.None);

        // Assert
        result.Status.Should().Be(SubmitUrlStatus.Ok);
        _capturedOptions!.PodcastId.Should().Be(podcast.Id);
    }

    [Fact(DisplayName =
        "When submit already includes podcastId, name lookup is skipped so a curator choice is not overwritten.")]
    public async Task podcast_id_is_not_replaced_by_name_lookup()
    {
        // Arrange
        var name = _fixture.CreateTitle();
        var chosen = _fixture.CreateGuid();
        var other = _fixture.CreatePodcast(p => p.Name = name);
        _storedPodcasts = [other];
        var request = new SubmitUrlRequest
        {
            Url = new Uri($"https://example.com/{_fixture.Create<string>()}"),
            PodcastId = chosen,
            PodcastName = name
        };
        var sut = _mocker.CreateInstance<SubmitUrlService>();

        // Act
        var result = await sut.SubmitAsync(request, CancellationToken.None);

        // Assert
        result.Status.Should().Be(SubmitUrlStatus.Ok);
        _capturedOptions!.PodcastId.Should().Be(chosen);
        _mocker.GetMock<IPodcastRepository>().Verify(
            r => r.GetAllBy(It.IsAny<Expression<Func<Podcast, bool>>>()),
            Times.Never);
    }

    [Fact(DisplayName =
        "When the submitted name matches no podcast, submit continues without an id so a series can be created.")]
    public async Task missing_name_leaves_podcast_id_unset()
    {
        // Arrange
        var name = _fixture.CreateTitle();
        _storedPodcasts = [];
        var request = new SubmitUrlRequest
        {
            Url = new Uri($"https://example.com/{_fixture.Create<string>()}"),
            PodcastName = name
        };
        var sut = _mocker.CreateInstance<SubmitUrlService>();

        // Act
        var result = await sut.SubmitAsync(request, CancellationToken.None);

        // Assert
        result.Status.Should().Be(SubmitUrlStatus.Ok);
        _capturedOptions!.PodcastId.Should().BeNull();
        _capturedOptions.PodcastName.Should().Be(name);
    }

    [Fact(DisplayName =
        "When submit references a podcast id that does not exist, the API returns not-found instead of creating a series.")]
    public async Task missing_podcast_id_maps_to_not_found()
    {
        // Arrange
        var missingId = _fixture.CreateGuid();
        _mocker.GetMock<IUrlSubmitter>()
            .Setup(s => s.Submit(
                It.IsAny<Uri>(),
                It.IsAny<IndexingContext>(),
                It.IsAny<SubmitOptions>()))
            .ThrowsAsync(new SubmitPodcastNotFoundException(missingId));
        var request = new SubmitUrlRequest
        {
            Url = new Uri($"https://example.com/{_fixture.Create<string>()}"),
            PodcastId = missingId
        };
        var sut = _mocker.CreateInstance<SubmitUrlService>();

        // Act
        var result = await sut.SubmitAsync(request, CancellationToken.None);

        // Assert
        result.Status.Should().Be(SubmitUrlStatus.PodcastNotFound);
    }

    [Fact(DisplayName =
        "When the submitter reports an ambiguous name, the API maps that to conflict with the podcast id list.")]
    public async Task submitter_ambiguous_name_maps_to_conflict()
    {
        // Arrange
        var name = _fixture.CreateTitle();
        var firstId = _fixture.CreateGuid();
        var secondId = _fixture.CreateGuid();
        _storedPodcasts = [];
        _mocker.GetMock<IUrlSubmitter>()
            .Setup(s => s.Submit(
                It.IsAny<Uri>(),
                It.IsAny<IndexingContext>(),
                It.IsAny<SubmitOptions>()))
            .ThrowsAsync(new AmbiguousPodcastNameException(name, [firstId, secondId]));
        var request = new SubmitUrlRequest
        {
            Url = new Uri($"https://example.com/{_fixture.Create<string>()}"),
            PodcastName = name
        };
        var sut = _mocker.CreateInstance<SubmitUrlService>();

        // Act
        var result = await sut.SubmitAsync(request, CancellationToken.None);

        // Assert
        result.Status.Should().Be(SubmitUrlStatus.Conflict);
        result.AmbiguousPodcasts.Should().BeEquivalentTo([firstId, secondId]);
    }

    [Fact(DisplayName =
        "When two TvShows share a name, submit is a 409 that keeps the parent ids and includes content kind TvShowEpisode and the parent name.")]
    public async Task ambiguous_tv_show_name_is_a_conflict_with_kind_and_parent_name()
    {
        // Arrange
        var parentName = _fixture.CreateTitle();
        var firstId = _fixture.CreateGuid();
        var secondId = _fixture.CreateGuid();
        _mocker.GetMock<IUrlSubmitter>()
            .Setup(s => s.Submit(
                It.IsAny<Uri>(),
                It.IsAny<IndexingContext>(),
                It.IsAny<SubmitOptions>()))
            .ThrowsAsync(new AmbiguousParentNameException(
                SubmitClassification.TvShowEpisode,
                parentName,
                [firstId, secondId]));
        var request = new SubmitUrlRequest
        {
            Url = new Uri($"https://example.com/{_fixture.Create<string>()}")
        };
        var sut = _mocker.CreateInstance<SubmitUrlService>();

        // Act
        var result = await sut.SubmitAsync(request, CancellationToken.None);

        // Assert
        result.Status.Should().Be(SubmitUrlStatus.Conflict);
        result.ContentKind.Should().Be(SubmitClassification.TvShowEpisode);
        result.ParentName.Should().Be(parentName);
        result.AmbiguousPodcasts.Should().BeEquivalentTo([firstId, secondId]);
    }

    [Fact(DisplayName =
        "When submit classifies a URL as rejected, the API does not return success.")]
    public async Task rejected_classification_is_not_ok()
    {
        // Arrange
        _mocker.GetMock<IUrlSubmitter>()
            .Setup(s => s.Submit(
                It.IsAny<Uri>(),
                It.IsAny<IndexingContext>(),
                It.IsAny<SubmitOptions>()))
            .ReturnsAsync(new SubmitResult(
                SubmitResultState.None,
                SubmitResultState.None,
                ContentKind: SubmitClassification.Episode,
                Rejected: true));
        var request = new SubmitUrlRequest
        {
            Url = new Uri($"https://example.com/{_fixture.Create<string>()}")
        };
        var sut = _mocker.CreateInstance<SubmitUrlService>();

        // Act
        var result = await sut.SubmitAsync(request, CancellationToken.None);

        // Assert
        result.Status.Should().Be(SubmitUrlStatus.Rejected);
        result.Result!.ContentKind.Should().Be(SubmitClassification.Episode);
        result.Result.Rejected.Should().BeTrue();
    }

    [Theory(DisplayName =
        "When a submit is refused because the name it would create is a live redirect source, the API maps it to " +
        "RedirectConflict, and when the redirect store was unreadable to the retryable RedirectCheckUnavailable, " +
        "both carrying the refusal message and the result, instead of the generic Rejected (#1792).")]
    [InlineData(RedditPodcastPoster.UrlSubmission.Services.CatalogueParentNameOutcome.Blocked, SubmitUrlStatus.RedirectConflict)]
    [InlineData(RedditPodcastPoster.UrlSubmission.Services.CatalogueParentNameOutcome.Unavailable, SubmitUrlStatus.RedirectCheckUnavailable)]
    public async Task redirect_refusal_is_mapped_to_its_own_status(
        RedditPodcastPoster.UrlSubmission.Services.CatalogueParentNameOutcome outcome, SubmitUrlStatus expected)
    {
        // Arrange
        var refusal = new RedditPodcastPoster.UrlSubmission.Services.CatalogueNameRedirectRefusal(
            outcome, "name is a redirect source", "tv/a", "b");
        _mocker.GetMock<IUrlSubmitter>()
            .Setup(s => s.Submit(It.IsAny<Uri>(), It.IsAny<IndexingContext>(), It.IsAny<SubmitOptions>()))
            .ReturnsAsync(new SubmitResult(
                SubmitResultState.None,
                SubmitResultState.None,
                ContentKind: SubmitClassification.TvShowEpisode,
                Rejected: true,
                RejectionMessage: refusal.Message,
                NameRedirectRefusal: refusal));
        var request = new SubmitUrlRequest { Url = new Uri($"https://example.com/{_fixture.Create<string>()}") };
        var sut = _mocker.CreateInstance<SubmitUrlService>();

        // Act
        var result = await sut.SubmitAsync(request, CancellationToken.None);

        // Assert
        result.Status.Should().Be(expected);
        result.Message.Should().Be("name is a redirect source");
        result.Result!.NameRedirectRefusal.Should().Be(refusal);
    }

    [Fact(DisplayName =
        "A submit refused because another film holds the new film's name is mapped to FilmNameConflict, carrying the " +
        "message and the result, instead of the generic Rejected.")]
    public async Task film_name_conflict_is_mapped_to_its_own_status()
    {
        // Arrange
        var conflict = new FilmNameConflict(_fixture.Create<Guid>(), _fixture.Create<string>());
        _mocker.GetMock<IUrlSubmitter>()
            .Setup(s => s.Submit(It.IsAny<Uri>(), It.IsAny<IndexingContext>(), It.IsAny<SubmitOptions>()))
            .ReturnsAsync(new SubmitResult(
                SubmitResultState.None,
                SubmitResultState.None,
                ContentKind: SubmitClassification.Film,
                Rejected: true,
                RejectionMessage: conflict.Message,
                FilmNameConflict: conflict));
        var request = new SubmitUrlRequest { Url = new Uri($"https://example.com/{_fixture.Create<string>()}") };
        var sut = _mocker.CreateInstance<SubmitUrlService>();

        // Act
        var result = await sut.SubmitAsync(request, CancellationToken.None);

        // Assert
        result.Status.Should().Be(SubmitUrlStatus.FilmNameConflict);
        result.Message.Should().Be(conflict.Message);
        result.Result!.FilmNameConflict.Should().Be(conflict);
    }

    [Fact(DisplayName =
        "When submit needs a curator, the API does not return success.")]
    public async Task curator_hold_is_not_ok()
    {
        // Arrange
        _mocker.GetMock<IUrlSubmitter>()
            .Setup(s => s.Submit(
                It.IsAny<Uri>(),
                It.IsAny<IndexingContext>(),
                It.IsAny<SubmitOptions>()))
            .ReturnsAsync(new SubmitResult(
                SubmitResultState.None,
                SubmitResultState.None,
                ContentKind: SubmitClassification.Episode,
                RequiresCurator: true));
        var request = new SubmitUrlRequest
        {
            Url = new Uri($"https://example.com/{_fixture.Create<string>()}")
        };
        var sut = _mocker.CreateInstance<SubmitUrlService>();

        // Act
        var result = await sut.SubmitAsync(request, CancellationToken.None);

        // Assert
        result.Status.Should().Be(SubmitUrlStatus.RequiresCurator);
        result.Result!.RequiresCurator.Should().BeTrue();
        result.Result.ContentKind.Should().Be(SubmitClassification.Episode);
    }

    [Fact(DisplayName =
        "When a TV submit has no series name, the API does not return success " +
        "and reports that the series name is required.")]
    public async Task missing_series_name_is_not_ok()
    {
        // Arrange
        var message = "TV submit needs a series name before it can be stored.";
        _mocker.GetMock<IUrlSubmitter>()
            .Setup(s => s.Submit(
                It.IsAny<Uri>(),
                It.IsAny<IndexingContext>(),
                It.IsAny<SubmitOptions>()))
            .ThrowsAsync(new InvalidOperationException(message));
        var request = new SubmitUrlRequest
        {
            Url = new Uri($"https://example.com/{_fixture.Create<string>()}")
        };
        var sut = _mocker.CreateInstance<SubmitUrlService>();

        // Act
        var result = await sut.SubmitAsync(request, CancellationToken.None);

        // Assert
        result.Status.Should().NotBe(SubmitUrlStatus.Ok);
        result.Status.Should().Be(SubmitUrlStatus.Failed);
        result.Message.Should().Be(message);
    }

    [Fact(DisplayName =
        "When submit includes PrefetchedMeta from prepare cache, SubmitOptions forwards that specimen " +
        "so the submitter can skip a second scrape (submitUsesPrefetchedMetaWhenCached).")]
    public async Task prefetched_meta_is_forwarded_into_submit_options()
    {
        // Arrange
        var meta = new NonPodcastServiceItemMetaData(
            Title: _fixture.CreateTitle(),
            Description: _fixture.Create<string>(),
            ShowName: _fixture.CreateTitle(),
            Publisher: _fixture.Create<string>());
        var request = new SubmitUrlRequest
        {
            Url = new Uri($"https://example.com/{_fixture.Create<string>()}"),
            PrefetchedMeta = meta
        };
        var sut = _mocker.CreateInstance<SubmitUrlService>();

        // Act
        var result = await sut.SubmitAsync(request, CancellationToken.None);

        // Assert
        result.Status.Should().Be(SubmitUrlStatus.Ok);
        _capturedOptions.Should().NotBeNull();
        _capturedOptions!.PrefetchedMeta.Should().Be(meta);
    }

    [Fact(DisplayName =
        "When PrefetchedMeta is omitted on submit, SubmitOptions.PrefetchedMeta stays null " +
        "so the submitter falls back to live extract.")]
    public async Task omitted_prefetched_meta_leaves_submit_options_null()
    {
        // Arrange
        var request = new SubmitUrlRequest
        {
            Url = new Uri($"https://example.com/{_fixture.Create<string>()}")
        };
        var sut = _mocker.CreateInstance<SubmitUrlService>();

        // Act
        var result = await sut.SubmitAsync(request, CancellationToken.None);

        // Assert
        result.Status.Should().Be(SubmitUrlStatus.Ok);
        _capturedOptions.Should().NotBeNull();
        _capturedOptions!.PrefetchedMeta.Should().BeNull();
    }

    [Fact(DisplayName =
        "Submit URL DTO ToModel round-trips identityDecision select and selectedIdentityKey into SubmitOptions " +
        "so a curator can complete an ambiguous identity hold.")]
    public async Task identity_decision_select_round_trips_into_submit_options()
    {
        // Arrange
        var tmdbId = _fixture.CreateTmdbId();
        var selectedKey = $"tmdb:{tmdbId}";
        var dto = new global::Api.Dtos.SubmitUrlRequest
        {
            Url = new Uri($"https://www.youtube.com/watch?v={_fixture.CreateYouTubeId()}"),
            IdentityDecision = "select",
            SelectedIdentityKey = selectedKey
        };
        var request = dto.ToModel();
        var sut = _mocker.CreateInstance<SubmitUrlService>();

        // Act
        var result = await sut.SubmitAsync(request, CancellationToken.None);

        // Assert
        result.Status.Should().Be(SubmitUrlStatus.Ok);
        _capturedOptions.Should().NotBeNull();
        _capturedOptions!.IdentityChoice.Should().Be(
            RedditPodcastPoster.Catalogue.Authority.CatalogueIdentityChoice.Select);
        _capturedOptions.SelectedIdentityKey.Should().Be(selectedKey);
    }

    [Fact(DisplayName =
        "When adding a supported language fails with CatalogueLanguageRegistrationException, " +
        "submit returns BadRequest so the handler responds 400 instead of InternalError.")]
    public async Task language_registration_failure_is_bad_request()
    {
        // Arrange
        var message = "Could not add the supported language.";
        _mocker.GetMock<IUrlSubmitter>()
            .Setup(s => s.Submit(
                It.IsAny<Uri>(),
                It.IsAny<IndexingContext>(),
                It.IsAny<SubmitOptions>()))
            .ThrowsAsync(new RedditPodcastPoster.UrlSubmission.Languages.CatalogueLanguageRegistrationException(message));
        var sut = _mocker.CreateInstance<SubmitUrlService>();

        // Act
        var result = await sut.SubmitAsync(
            new SubmitUrlRequest { Url = new Uri($"https://example.com/{_fixture.Create<string>()}") },
            CancellationToken.None);

        // Assert
        result.Status.Should().Be(SubmitUrlStatus.BadRequest);
        result.Message.Should().Be(message);
    }

    [Fact(DisplayName =
        "When submit content types are on and a curator files a BBC News page under a news organisation, the API rejects it " +
        "with the G5 message instead of the generic platform-URL 400, and nothing is submitted (#1211 G5).")]
    public async Task bbc_news_with_parent_target_is_rejected_with_message()
    {
        // Arrange
        _mocker.Use(Options.Create(new SubmitContentTypesOptions { Enabled = true }));
        var request = new SubmitUrlRequest
        {
            Url = new Uri($"https://www.bbc.co.uk/news/{_fixture.CreateGuid():N}"),
            ParentKind = nameof(CatalogueParentKind.NewsOrganisation),
            ParentId = _fixture.CreateGuid(),
            ParentName = _fixture.CreateTitle()
        };
        var sut = _mocker.CreateInstance<SubmitUrlService>();

        // Act
        var result = await sut.SubmitAsync(request, CancellationToken.None);

        // Assert
        result.Status.Should().Be(SubmitUrlStatus.Rejected);
        result.Result!.Rejected.Should().BeTrue();
        result.Result.RejectionMessage.Should().Be(BbcNewsSubmitRejection.Message);
        result.Result.ContentKind.Should().Be(SubmitClassification.NewsReport);
        _mocker.GetMock<IUrlSubmitter>().Verify(
            s => s.Submit(It.IsAny<Uri>(), It.IsAny<IndexingContext>(), It.IsAny<SubmitOptions>()),
            Times.Never);
    }

    [Fact(DisplayName =
        "When submit content types are on and a BBC News page names a podcast shared by several rows, the API rejects it " +
        "with the G5 message instead of an ambiguous-name conflict (#1211 G5).")]
    public async Task bbc_news_with_ambiguous_podcast_name_is_rejected_not_conflict()
    {
        // Arrange
        _mocker.Use(Options.Create(new SubmitContentTypesOptions { Enabled = true }));
        var name = _fixture.CreateTitle();
        _storedPodcasts = [_fixture.CreatePodcast(p => p.Name = name), _fixture.CreatePodcast(p => p.Name = name)];
        var request = new SubmitUrlRequest
        {
            Url = new Uri($"https://www.bbc.com/news/articles/{_fixture.CreateGuid():N}"),
            PodcastName = name
        };
        var sut = _mocker.CreateInstance<SubmitUrlService>();

        // Act
        var result = await sut.SubmitAsync(request, CancellationToken.None);

        // Assert
        result.Status.Should().Be(SubmitUrlStatus.Rejected);
        result.Result!.RejectionMessage.Should().Be(BbcNewsSubmitRejection.Message);
        result.AmbiguousPodcasts.Should().BeNull();
    }

    [Fact(DisplayName =
        "When submit content types are off, the API does not reject a BBC News page itself and leaves the submit to ingest, " +
        "because the G5 rejection is part of the content-types rollout.")]
    public async Task bbc_news_flag_off_is_not_rejected_by_the_api()
    {
        // Arrange
        var request = new SubmitUrlRequest
        {
            Url = new Uri($"https://www.bbc.co.uk/news/{_fixture.CreateGuid():N}"),
            ParentKind = nameof(CatalogueParentKind.NewsOrganisation),
            ParentId = _fixture.CreateGuid(),
            ParentName = _fixture.CreateTitle()
        };
        var sut = _mocker.CreateInstance<SubmitUrlService>();

        // Act
        var result = await sut.SubmitAsync(request, CancellationToken.None);

        // Assert
        result.Status.Should().NotBe(SubmitUrlStatus.Rejected);
        _mocker.GetMock<IUrlSubmitter>().Verify(
            s => s.Submit(request.Url, It.IsAny<IndexingContext>(), It.IsAny<SubmitOptions>()),
            Times.Once);
    }

    [Fact(DisplayName =
        "A curator submit with no service-link conflict answer asks the submitter to prompt on a conflict, so a " +
        "conflicting episode is never overwritten or duplicated without a choice (#1416).")]
    public async Task first_submit_prompts_on_service_link_conflict()
    {
        // Arrange
        var request = CuratorRequest();
        var sut = _mocker.CreateInstance<SubmitUrlService>();

        // Act
        await sut.SubmitAsync(request, CancellationToken.None);

        // Assert
        _capturedOptions!.ServiceLinkConflict.Should().Be(ServiceLinkConflictChoice.Prompt);
        _capturedOptions.ServiceLinkConflictEpisodeId.Should().BeNull();
    }

    [Fact(DisplayName =
        "Submit URL DTO ToModel round-trips serviceLinkConflictDecision overwrite and the held episode id into " +
        "SubmitOptions, so the curator's answer applies to the episode they were shown (#1416).")]
    public async Task service_link_conflict_overwrite_round_trips_into_submit_options()
    {
        // Arrange
        var episodeId = _fixture.CreateGuid();
        var dto = new global::Api.Dtos.SubmitUrlRequest
        {
            Url = new Uri($"https://open.spotify.com/episode/{_fixture.CreateSpotifyId()}"),
            ServiceLinkConflictDecision = "overwrite",
            ServiceLinkConflictEpisodeId = episodeId
        };
        var sut = _mocker.CreateInstance<SubmitUrlService>();

        // Act
        var model = dto.ToModel();
        model.CanResolveServiceLinkConflict.Should().BeFalse("the curator flag is never mapped from the body");
        model.CanResolveServiceLinkConflict = true;
        await sut.SubmitAsync(model, CancellationToken.None);

        // Assert
        _capturedOptions!.ServiceLinkConflict.Should().Be(ServiceLinkConflictChoice.Overwrite);
        _capturedOptions.ServiceLinkConflictEpisodeId.Should().Be(episodeId);
    }

    [Fact(DisplayName =
        "An unknown serviceLinkConflictDecision is a bad request and nothing is submitted.")]
    public async Task unknown_service_link_conflict_decision_is_bad_request()
    {
        // Arrange
        var request = CuratorRequest();
        request.ServiceLinkConflictDecision = _fixture.CreateTitle();
        var sut = _mocker.CreateInstance<SubmitUrlService>();

        // Act
        var result = await sut.SubmitAsync(request, CancellationToken.None);

        // Assert
        result.Status.Should().Be(SubmitUrlStatus.BadRequest);
        _mocker.GetMock<IUrlSubmitter>().Verify(
            s => s.Submit(It.IsAny<Uri>(), It.IsAny<IndexingContext>(), It.IsAny<SubmitOptions>()),
            Times.Never);
    }

    [Fact(DisplayName =
        "When the submitter holds on a service-link conflict, the API answers ServiceLinkConflictDecisionRequired " +
        "and indexes nothing, because nothing was written.")]
    public async Task service_link_conflict_hold_requires_a_decision()
    {
        // Arrange
        var hold = new ServiceLinkConflictHold(
            _fixture.CreateGuid(), _fixture.CreateTitle(), DomainTestFixture.UtcAtTime(-1, _fixture.CreateNonMidnightTimeOfDay()), []);
        _mocker.GetMock<IUrlSubmitter>()
            .Setup(s => s.Submit(It.IsAny<Uri>(), It.IsAny<IndexingContext>(), It.IsAny<SubmitOptions>()))
            .ReturnsAsync(new SubmitResult(SubmitResultState.None, SubmitResultState.None, ServiceLinkConflict: hold));
        var sut = _mocker.CreateInstance<SubmitUrlService>();

        // Act
        var result = await sut.SubmitAsync(CuratorRequest(), CancellationToken.None);

        // Assert
        result.Status.Should().Be(SubmitUrlStatus.ServiceLinkConflictDecisionRequired);
        result.Result!.ServiceLinkConflict.Should().Be(hold);
        _mocker.GetMock<IEpisodeSearchIndexerService>().Verify(
            s => s.IndexEpisode(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact(DisplayName =
        "When an overwrite split the stored links off into a new episode, the API indexes the overwritten episode " +
        "and the split-off episode in one call, so search shows each link once (#1484).")]
    public async Task overwrite_indexes_episode_and_split_off()
    {
        // Arrange
        var episode = _fixture.CreateEpisode();
        var splitOff = _fixture.CreateEpisode();
        _mocker.GetMock<IUrlSubmitter>()
            .Setup(s => s.Submit(It.IsAny<Uri>(), It.IsAny<IndexingContext>(), It.IsAny<SubmitOptions>()))
            .ReturnsAsync(new SubmitResult(
                SubmitResultState.Enriched, SubmitResultState.None, Episode: episode, SplitOffEpisode: splitOff));
        var sut = _mocker.CreateInstance<SubmitUrlService>();

        // Act
        var request = CuratorRequest();
        request.ServiceLinkConflictDecision = "overwrite";
        request.ServiceLinkConflictEpisodeId = episode.Id;
        var result = await sut.SubmitAsync(request, CancellationToken.None);

        // Assert
        result.Status.Should().Be(SubmitUrlStatus.Ok);
        var indexer = _mocker.GetMock<IEpisodeSearchIndexerService>();
        indexer.Verify(s => s.IndexEpisodes(
                It.Is<IEnumerable<Guid>>(ids => ids.SequenceEqual(new[] { episode.Id, splitOff.Id })),
                It.IsAny<CancellationToken>()),
            Times.Once);
        indexer.Verify(s => s.IndexEpisode(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact(DisplayName =
        "When the curator answers cancel to a service-link conflict, the API reports cancelled without submitting " +
        "or indexing anything, so no submit path can write (#1483).")]
    public async Task service_link_conflict_cancel_is_cancelled()
    {
        // Arrange
        var request = CuratorRequest();
        request.ServiceLinkConflictDecision = "cancel";
        var sut = _mocker.CreateInstance<SubmitUrlService>();

        // Act
        var result = await sut.SubmitAsync(request, CancellationToken.None);

        // Assert
        result.Status.Should().Be(SubmitUrlStatus.Cancelled);
        _mocker.GetMock<IUrlSubmitter>().Verify(
            s => s.Submit(It.IsAny<Uri>(), It.IsAny<IndexingContext>(), It.IsAny<SubmitOptions>()), Times.Never);
        _mocker.GetMock<IEpisodeSearchIndexerService>().Verify(
            s => s.IndexEpisode(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
        _mocker.GetMock<IPlayableSearchDocumentSwap>().Verify(
            s => s.UploadAsync(It.IsAny<IReadOnlyList<EpisodeSearchRecord>>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact(DisplayName =
        "A caller without the curate scope is never asked about a service-link conflict and cannot overwrite: " +
        "submit creates a new episode whatever decision the body carries (#1416).")]
    public async Task non_curator_overwrite_creates_new()
    {
        // Arrange
        var request = new SubmitUrlRequest
        {
            Url = new Uri($"https://open.spotify.com/episode/{_fixture.CreateSpotifyId()}"),
            ServiceLinkConflictDecision = "overwrite",
            ServiceLinkConflictEpisodeId = _fixture.CreateGuid()
        };
        var sut = _mocker.CreateInstance<SubmitUrlService>();

        // Act
        var result = await sut.SubmitAsync(request, CancellationToken.None);

        // Assert
        result.Status.Should().NotBe(SubmitUrlStatus.BadRequest);
        _capturedOptions!.ServiceLinkConflict.Should().Be(ServiceLinkConflictChoice.CreateNew);
        _capturedOptions.ServiceLinkConflictEpisodeId.Should().BeNull();
    }

    [Fact(DisplayName =
        "A caller without the curate scope may send an unreadable service-link decision without a bad request, " +
        "because the decision is ignored for them.")]
    public async Task non_curator_unknown_decision_is_ignored()
    {
        // Arrange
        var request = new SubmitUrlRequest
        {
            Url = new Uri($"https://open.spotify.com/episode/{_fixture.CreateSpotifyId()}"),
            ServiceLinkConflictDecision = _fixture.CreateTitle()
        };
        var sut = _mocker.CreateInstance<SubmitUrlService>();

        // Act
        var result = await sut.SubmitAsync(request, CancellationToken.None);

        // Assert
        result.Status.Should().NotBe(SubmitUrlStatus.BadRequest);
        _capturedOptions!.ServiceLinkConflict.Should().Be(ServiceLinkConflictChoice.CreateNew);
    }

    private SubmitUrlRequest CuratorRequest() =>
        new()
        {
            Url = new Uri($"https://open.spotify.com/episode/{_fixture.CreateSpotifyId()}"),
            CanResolveServiceLinkConflict = true
        };

    private static string FlipCasing(string value)
    {
        var upper = value.ToUpperInvariant();
        return string.Equals(upper, value, StringComparison.Ordinal)
            ? value.ToLowerInvariant()
            : upper;
    }

    private static async IAsyncEnumerable<Podcast> ToAsyncEnumerable(IEnumerable<Podcast> items)
    {
        foreach (var item in items)
        {
            yield return item;
            await Task.Yield();
        }
    }
}
