using System.Linq.Expressions;
using FluentAssertions;
using Microsoft.Extensions.Options;
using Moq;
using Moq.AutoMock;
using RedditPodcastPoster.Catalogue.Authority;
using RedditPodcastPoster.Episodes.Logging;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.Models.Catalogue;
using RedditPodcastPoster.Models.Cosmos;
using RedditPodcastPoster.Models.Discovery;
using RedditPodcastPoster.Models.Episodes;
using RedditPodcastPoster.Models.Films;
using RedditPodcastPoster.Models.News;
using RedditPodcastPoster.Models.Services;
using RedditPodcastPoster.Models.TvShows;
using RedditPodcastPoster.Persistence.Abstractions.FileKeys;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using RedditPodcastPoster.PodcastServices.Abstractions;
using RedditPodcastPoster.PodcastServices.Abstractions.Categorisers;
using RedditPodcastPoster.PodcastServices.Abstractions.Models;
using RedditPodcastPoster.UrlSubmission.Adaptors;
using RedditPodcastPoster.UrlSubmission.Categorisation;
using RedditPodcastPoster.UrlSubmission.Models;
using RedditPodcastPoster.UrlSubmission.Processors;
using RedditPodcastPoster.UrlSubmission.Services;
using RedditPodcastPoster.UrlSubmission.Submitters;
using RedditPodcastPoster.UrlSubmission.Tests.Support;
using Xunit;

namespace RedditPodcastPoster.UrlSubmission.Tests.BusinessRules.UrlSubmission;

/// <summary>
/// Discovery submits (curator submit and supervisor apply) derive the same classification signals as the toolbar
/// submit, so a discovered film or TV show episode is kind-classified and its result carries what the curation host
/// records and indexes. Every rule runs through the real <see cref="DiscoveryUrlSubmitter"/> and
/// <see cref="DiscoveryResultProcessor"/>; the categoriser output and all ids and names are synthetic.
/// Until a Spotify / Apple / YouTube kind signal exists (#1200's product rule), the categoriser states that yield a
/// film or TV show episode here are synthetic: the real <see cref="UrlCategoriser"/> never resolves a non-podcast item
/// for a discovery URL, so these tests pin the plumbing, not that discovery creates films or TV episodes today.
/// </summary>
public class DiscoveryKindClassificationRules
{
    private readonly DomainTestFixture _fixture = new();
    private readonly AutoMocker _mocker = new();
    private readonly List<Film> _films = [];
    private readonly List<TvShow> _shows = [];
    private readonly List<TvShowEpisode> _tvEpisodes = [];
    private readonly List<SubmitOptions> _processedOptions = [];

    public DiscoveryKindClassificationRules()
    {
        _mocker.Use<TimeProvider>(TimeProvider.System);
        _mocker.Use<ISubmitResultAdaptor>(new SubmitResultAdaptor());
        _mocker.Use<INonPodcastServiceAdapterResolver>(NonPodcastSubmitAdapterResolverSupport.Create());
        // No podcast, news organisation or TV show owns the discovered channel: the podcast pipeline runs.
        _mocker.GetMock<IEpisodeUrlRouter>()
            .Setup(r => r.RouteByOwner(It.IsAny<Uri>(), It.IsAny<IndexingContext>()))
            .ReturnsAsync(new EpisodeUrlRoute(null, null, null));
        _mocker.GetMock<ICatalogueIdentityEnricher>()
            .Setup(x => x.ResolveFilmAsync(It.IsAny<string>(), It.IsAny<int?>(), It.IsAny<CatalogueIdentityChoice>(),
                It.IsAny<string?>(), It.IsAny<CancellationToken>(), It.IsAny<TimeSpan?>()))
            .ReturnsAsync(CatalogueIdentityAdmission.Proceed());
        _mocker.GetMock<ICatalogueIdentityEnricher>()
            .Setup(x => x.ResolveTvShowEpisodeAsync(It.IsAny<TvShow>(), It.IsAny<string>(),
                It.IsAny<CatalogueIdentityChoice>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(CatalogueIdentityAdmission.Proceed());
        _mocker.GetMock<IFileKeyAllocator>()
            .Setup(x => x.Allocate(It.IsAny<FileKeyKind>(), It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<string?>()))
            .ReturnsAsync((FileKeyKind _, string _, Guid id, string? _) => $"synthetic-{id:N}");
        _mocker.GetMock<ICatalogueSubmitEnrichment>()
            .Setup(x => x.Enrich(It.IsAny<Film>(), It.IsAny<CategorisedItem>()))
            .ReturnsAsync(new SubmitEpisodeDetails(false, false, false));
        _mocker.GetMock<ICatalogueSubmitEnrichment>()
            .Setup(x => x.Enrich(It.IsAny<Playable>(), It.IsAny<Publisher>(), It.IsAny<CatalogueIndexingSource?>(),
                It.IsAny<CategorisedItem>()))
            .ReturnsAsync(new SubmitEpisodeDetails(false, false, false));
        _mocker.GetMock<IFilmRepository>()
            .Setup(x => x.GetBy(It.IsAny<Expression<Func<Film, bool>>>()))
            .ReturnsAsync((Expression<Func<Film, bool>> p) => _films.FirstOrDefault(p.Compile()));
        _mocker.GetMock<IFilmRepository>()
            .Setup(x => x.GetAllBy(It.IsAny<Expression<Func<Film, bool>>>()))
            .Returns((Expression<Func<Film, bool>> p) => _films.Where(p.Compile()).ToAsyncEnumerable());
        _mocker.GetMock<IFilmRepository>()
            .Setup(x => x.Save(It.IsAny<Film>()))
            .Callback<Film>(_films.Add)
            .Returns(Task.CompletedTask);
        _mocker.GetMock<ITvShowRepository>()
            .Setup(x => x.GetAllBy(It.IsAny<Expression<Func<TvShow, bool>>>()))
            .Returns((Expression<Func<TvShow, bool>> p) => ToAsync(_shows.Where(p.Compile())));
        _mocker.GetMock<ITvShowRepository>()
            .Setup(x => x.Save(It.IsAny<TvShow>()))
            .Callback<TvShow>(_shows.Add)
            .Returns(Task.CompletedTask);
        _mocker.GetMock<ITvShowEpisodeRepository>()
            .Setup(x => x.GetBy(It.IsAny<Expression<Func<TvShowEpisode, bool>>>()))
            .ReturnsAsync((Expression<Func<TvShowEpisode, bool>> p) => _tvEpisodes.FirstOrDefault(p.Compile()));
        _mocker.GetMock<ITvShowEpisodeRepository>()
            .Setup(x => x.Save(It.IsAny<TvShowEpisode>()))
            .Callback<TvShowEpisode>(_tvEpisodes.Add)
            .Returns(Task.CompletedTask);
    }

    private Uri YouTubeUrl() => new($"https://www.youtube.com/watch?v={_fixture.CreateYouTubeId()}");

    private Uri SpotifyUrl() => new($"https://open.spotify.com/episode/{_fixture.CreateSpotifyId()}");

    private Uri TubiUrl() => new($"https://tubitv.com/movies/{Math.Abs(_fixture.Create<int>())}/synthetic");

    private static DiscoveryResult Result(Uri? youTube = null, Uri? spotify = null) =>
        new() { Id = Guid.NewGuid(), Urls = new DiscoveryResultUrls { YouTube = youTube, Spotify = spotify } };

    private static SubmitOptions DiscoveryOptions() => new(null, true, CreationSource: EpisodeCreationSource.Discovery);

    private void UseFlag(bool enabled) =>
        _mocker.Use(Options.Create(new SubmitContentTypesOptions { Enabled = enabled }));

    /// <summary>The real categorised-item processor and kind submitter behind the discovery processor.</summary>
    private void UseRealPipeline()
    {
        _mocker.Use<ICatalogueKindSubmitter>(_mocker.CreateInstance<CatalogueKindSubmitter>());
        _mocker.GetMock<IServiceLinkConflictGate>()
            .Setup(x => x.Evaluate(It.IsAny<CategorisedItem>(), It.IsAny<SubmitOptions>()))
            .Returns(ServiceLinkConflictOutcome.Proceed);
        _mocker.Use<ICategorisedItemProcessor>(_mocker.CreateInstance<CategorisedItemProcessor>());
        _mocker.Use<IDiscoveryResultProcessor>(_mocker.CreateInstance<DiscoveryResultProcessor>());
    }

    /// <summary>Records the options the discovery processor hands on, and returns <paramref name="result"/>.</summary>
    private void UseRecordingProcessor(SubmitResult result)
    {
        _mocker.GetMock<ICategorisedItemProcessor>()
            .Setup(p => p.ProcessCategorisedItem(It.IsAny<CategorisedItem>(), It.IsAny<SubmitOptions>()))
            .Callback<CategorisedItem, SubmitOptions>((_, options) => _processedOptions.Add(options))
            .ReturnsAsync(result);
        _mocker.Use<IDiscoveryResultProcessor>(_mocker.CreateInstance<DiscoveryResultProcessor>());
    }

    private void CategoriserReturns(Uri url, CategorisedItem item) =>
        _mocker.GetMock<IUrlCategoriser>()
            .Setup(c => c.Categorise(It.IsAny<Podcast?>(), url, It.IsAny<IndexingContext>(), It.IsAny<bool>(),
                It.IsAny<NonPodcastServiceItemMetaData?>(), It.IsAny<bool>()))
            .ReturnsAsync(item);

    private static CategorisedItem NonPodcastItem(ResolvedNonPodcastServiceItem source) =>
        new(null, null, null, null, null, null, source, Service.Other);

    private ResolvedNonPodcastServiceItem FilmSource() =>
        new(StreamingService.Tubi, Url: TubiUrl(), Title: _fixture.CreateTitle(),
            Description: _fixture.Create<string>(), MadeAsFilm: true);

    private ResolvedNonPodcastServiceItem SeriesSource() =>
        FilmSource() with { ShowName = _fixture.CreateTitle(), MadeAsFilm = false };

    [Fact(DisplayName =
        "With content types on, a discovered item the categoriser resolves as made-as-film is stored as a Film and the result carries the Film kind, its id and its search source with no podcast episode, because the curation host records and indexes films directly.")]
    public async Task made_as_film_discovery_creates_film()
    {
        // Arrange
        UseFlag(true);
        var url = YouTubeUrl();
        CategoriserReturns(url, NonPodcastItem(FilmSource()));
        UseRealPipeline();
        var sut = _mocker.CreateInstance<DiscoveryUrlSubmitter>();

        // Act
        var result = await sut.Submit(Result(youTube: url), new IndexingContext(), DiscoveryOptions());

        // Assert
        var film = _films.Should().ContainSingle().Subject;
        result.State.Should().Be(DiscoverySubmitResultState.CreatedEpisode);
        result.Episode.Should().BeNull();
        result.ContentKind.Should().Be(SubmitClassification.Film);
        result.PlayableId.Should().Be(film.Id);
        result.ParentId.Should().BeNull();
        result.FilmSearchSource.Should().BeSameAs(film);
        result.CatalogueSearchSource.Should().BeNull();
    }

    [Fact(DisplayName =
        "With content types on, a discovered item the categoriser resolves with a series name is stored as a TV show episode under a new TV show, and the result carries the TvShowEpisode kind, the episode id, the show id and the search source, because the host indexes it at submit.")]
    public async Task series_discovery_creates_tv_show_episode()
    {
        // Arrange
        UseFlag(true);
        var url = SpotifyUrl();
        var source = SeriesSource();
        CategoriserReturns(url, NonPodcastItem(source));
        UseRealPipeline();
        var sut = _mocker.CreateInstance<DiscoveryUrlSubmitter>();

        // Act
        var result = await sut.Submit(Result(spotify: url), new IndexingContext(), DiscoveryOptions());

        // Assert
        var show = _shows.Should().ContainSingle().Subject;
        show.Name.Should().Be(source.ShowName);
        var episode = _tvEpisodes.Should().ContainSingle().Subject;
        result.State.Should().Be(DiscoverySubmitResultState.CreatedPodcastAndEpisode);
        result.Episode.Should().BeNull();
        result.ContentKind.Should().Be(SubmitClassification.TvShowEpisode);
        result.PlayableId.Should().Be(episode.Id);
        result.ParentId.Should().Be(show.Id);
        result.CatalogueSearchSource.Should().NotBeNull();
        result.CatalogueSearchSource!.Kind.Should().Be(CatalogueParentKind.TvShow);
        result.FilmSearchSource.Should().BeNull();
    }

    [Fact(DisplayName =
        "Re-submitting a discovered film that is already stored reports EpisodeAlreadyExists with the Film kind and its id and stores no second film, so a retry is a no-op.")]
    public async Task stored_film_is_reported_as_already_existing()
    {
        // Arrange
        UseFlag(true);
        var url = YouTubeUrl();
        CategoriserReturns(url, NonPodcastItem(FilmSource()));
        UseRealPipeline();
        var sut = _mocker.CreateInstance<DiscoveryUrlSubmitter>();
        await sut.Submit(Result(youTube: url), new IndexingContext(), DiscoveryOptions());

        // Act
        var result = await sut.Submit(Result(youTube: url), new IndexingContext(), DiscoveryOptions());

        // Assert
        var film = _films.Should().ContainSingle().Subject;
        result.State.Should().Be(DiscoverySubmitResultState.EpisodeAlreadyExists);
        result.ContentKind.Should().Be(SubmitClassification.Film);
        result.PlayableId.Should().Be(film.Id);
        result.FilmSearchSource.Should().BeNull();
    }

    [Fact(DisplayName =
        "With content types on, a discovered Spotify podcast episode is given podcast-service signals for its own URL and stays a podcast episode with a null content kind, so the host still indexes it through the episodes container.")]
    public async Task podcast_episode_keeps_podcast_path()
    {
        // Arrange
        UseFlag(true);
        var url = SpotifyUrl();
        CategoriserReturns(url, new CategorisedItem(null, null, null, null, null, null, null, Service.Spotify));
        var podcast = _fixture.CreatePodcast();
        var episode = _fixture.CreateStoredEpisode(podcast);
        UseRecordingProcessor(new SubmitResult(SubmitResultState.Created, SubmitResultState.None, Episode: episode));
        var sut = _mocker.CreateInstance<DiscoveryUrlSubmitter>();

        // Act
        var result = await sut.Submit(Result(spotify: url), new IndexingContext(), DiscoveryOptions());

        // Assert
        var signals = _processedOptions.Should().ContainSingle().Subject.ClassificationSignals;
        signals.Should().NotBeNull();
        signals!.Url.Should().Be(url);
        signals.PodcastServiceEpisode.Should().BeTrue();
        signals.MadeAsFilm.Should().BeFalse();
        signals.Series.Should().BeFalse();
        result.State.Should().Be(DiscoverySubmitResultState.CreatedEpisode);
        result.Episode.Should().BeSameAs(episode);
        result.ContentKind.Should().BeNull();
        result.PlayableId.Should().BeNull();
        result.CatalogueSearchSource.Should().BeNull();
        result.FilmSearchSource.Should().BeNull();
    }

    [Fact(DisplayName =
        "With content types off, discovery sets no classification signals, so a discovered item keeps today's podcast-episode path.")]
    public async Task flag_off_sets_no_signals()
    {
        // Arrange
        UseFlag(false);
        var url = YouTubeUrl();
        CategoriserReturns(url, NonPodcastItem(FilmSource()));
        var podcast = _fixture.CreatePodcast();
        UseRecordingProcessor(new SubmitResult(SubmitResultState.Created, SubmitResultState.Created,
            Episode: _fixture.CreateStoredEpisode(podcast)));
        var sut = _mocker.CreateInstance<DiscoveryUrlSubmitter>();

        // Act
        var result = await sut.Submit(Result(youTube: url), new IndexingContext(), DiscoveryOptions());

        // Assert
        _processedOptions.Should().ContainSingle().Which.ClassificationSignals.Should().BeNull();
        result.State.Should().Be(DiscoverySubmitResultState.CreatedPodcastAndEpisode);
        result.ContentKind.Should().BeNull();
    }

    [Theory(DisplayName =
        "A discovered item the classifier rejects or holds for a curator fails with a reason rather than an unknown-state error, so the curation host marks it errored with a readable message.")]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task rejected_or_curator_items_fail_with_reason(bool rejected, bool requiresCurator)
    {
        // Arrange
        UseFlag(true);
        var url = YouTubeUrl();
        CategoriserReturns(url, NonPodcastItem(FilmSource()));
        UseRecordingProcessor(new SubmitResult(SubmitResultState.None, SubmitResultState.None,
            ContentKind: SubmitClassification.Episode, Rejected: rejected, RequiresCurator: requiresCurator));
        var sut = _mocker.CreateInstance<DiscoveryUrlSubmitter>();

        // Act
        var act = () => sut.Submit(Result(youTube: url), new IndexingContext(), DiscoveryOptions());

        // Assert
        var thrown = await act.Should().ThrowAsync<InvalidOperationException>();
        thrown.Which.Message.Should().Contain(rejected ? "not accepted" : "curator");
    }

    [Theory(DisplayName =
        "A discovered item whose film, TV show or news organisation name is a live redirect source fails with a reason that says it is not retryable, and one whose redirect store could not be read fails with a reason that says retry shortly, so the curator can tell a hard refusal from a transient one (#1792).")]
    [InlineData(false, "not retryable")]
    [InlineData(true, "retry shortly")]
    public async Task redirect_refusals_fail_with_a_retryability_reason(bool unavailable, string expected)
    {
        // Arrange
        UseFlag(true);
        var url = YouTubeUrl();
        CategoriserReturns(url, NonPodcastItem(FilmSource()));
        var refusal = new RedditPodcastPoster.UrlSubmission.Services.CatalogueNameRedirectRefusal(
            unavailable
                ? RedditPodcastPoster.UrlSubmission.Services.CatalogueParentNameOutcome.Unavailable
                : RedditPodcastPoster.UrlSubmission.Services.CatalogueParentNameOutcome.Blocked,
            "the redirect detail");
        UseRecordingProcessor(new SubmitResult(SubmitResultState.None, SubmitResultState.None,
            ContentKind: SubmitClassification.Film, Rejected: true, RejectionMessage: refusal.Message,
            NameRedirectRefusal: refusal));
        var sut = _mocker.CreateInstance<DiscoveryUrlSubmitter>();

        // Act
        var act = () => sut.Submit(Result(youTube: url), new IndexingContext(), DiscoveryOptions());

        // Assert
        var thrown = await act.Should().ThrowAsync<InvalidOperationException>();
        thrown.Which.Message.Should().Contain(expected).And.Contain("the redirect detail");
    }

    [Fact(DisplayName =
        "Signals a caller already supplied are kept, so discovery never overrides an explicit classification.")]
    public async Task caller_signals_are_kept()
    {
        // Arrange
        UseFlag(true);
        var url = YouTubeUrl();
        CategoriserReturns(url, NonPodcastItem(FilmSource()));
        var podcast = _fixture.CreatePodcast();
        UseRecordingProcessor(new SubmitResult(SubmitResultState.Created, SubmitResultState.None,
            Episode: _fixture.CreateStoredEpisode(podcast)));
        var supplied = new SubmitClassificationSignals(url, News: true);
        var sut = _mocker.CreateInstance<DiscoveryUrlSubmitter>();

        // Act
        await sut.Submit(Result(youTube: url), new IndexingContext(), DiscoveryOptions() with { ClassificationSignals = supplied });

        // Assert
        _processedOptions.Should().ContainSingle().Which.ClassificationSignals.Should().BeSameAs(supplied);
    }

    [Fact(DisplayName =
        "With content types on and the real pipeline, a discovered Spotify episode of a stored podcast is declined by the kind submitter and added through the podcast pipeline: no film or TV item is saved, the content kind is null and the episode is returned.")]
    public async Task podcast_episode_on_real_pipeline_keeps_podcast_path()
    {
        // Arrange
        UseFlag(true);
        var url = SpotifyUrl();
        var podcast = _fixture.CreatePodcast();
        CategoriserReturns(url, new CategorisedItem(podcast, [], null, null, null, null, null, Service.Spotify));
        var episode = _fixture.CreateStoredEpisode(podcast);
        _mocker.GetMock<IPodcastProcessor>()
            .Setup(p => p.AddEpisodeToExistingPodcast(It.IsAny<CategorisedItem>()))
            .ReturnsAsync(new SubmitResult(SubmitResultState.Created, SubmitResultState.None, Episode: episode));
        UseRealPipeline();
        var sut = _mocker.CreateInstance<DiscoveryUrlSubmitter>();

        // Act
        var result = await sut.Submit(Result(spotify: url), new IndexingContext(), DiscoveryOptions());

        // Assert
        _mocker.GetMock<IPodcastProcessor>().Verify(p => p.AddEpisodeToExistingPodcast(It.IsAny<CategorisedItem>()),
            Times.Once);
        _mocker.GetMock<IEpisodeRepository>().Verify(r => r.Save(episode), Times.Once);
        _films.Should().BeEmpty();
        _shows.Should().BeEmpty();
        _tvEpisodes.Should().BeEmpty();
        result.State.Should().Be(DiscoverySubmitResultState.CreatedEpisode);
        result.Episode.Should().BeSameAs(episode);
        result.ContentKind.Should().BeNull();
        result.PlayableId.Should().BeNull();
        result.CatalogueSearchSource.Should().BeNull();
        result.FilmSearchSource.Should().BeNull();
    }

    [Fact(DisplayName =
        "When a podcast episode already owns a discovered URL the kind submitter would classify as a film, the result is EpisodeAlreadyExists with that episode's id and a null content kind, so the host records the existing episode instead of losing its id.")]
    public async Task existing_podcast_episode_id_is_kept()
    {
        // Arrange
        UseFlag(true);
        var url = YouTubeUrl();
        var existing = _fixture.CreateStoredEpisode(_fixture.CreatePodcast());
        CategoriserReturns(url,
            new CategorisedItem(null, null, existing, null, null, null, FilmSource(), Service.Other));
        UseRealPipeline();
        var sut = _mocker.CreateInstance<DiscoveryUrlSubmitter>();

        // Act
        var result = await sut.Submit(Result(youTube: url), new IndexingContext(), DiscoveryOptions());

        // Assert
        _films.Should().BeEmpty();
        result.State.Should().Be(DiscoverySubmitResultState.EpisodeAlreadyExists);
        result.Episode.Should().BeNull();
        result.ContentKind.Should().BeNull();
        result.PlayableId.Should().Be(existing.Id);
    }

    [Fact(DisplayName =
        "A Vimeo item the real kind submitter holds for a curator (caller-supplied signals, not curator-confirmed) fails with a curator reason, so the defensive guard is exercised from a real classification.")]
    public async Task vimeo_curator_hold_through_real_kind_submitter_fails_with_reason()
    {
        // Arrange
        UseFlag(true);
        var url = YouTubeUrl();
        CategoriserReturns(url, NonPodcastItem(FilmSource()));
        UseRealPipeline();
        var vimeo = new SubmitClassificationSignals(new Uri($"https://vimeo.com/{Math.Abs(_fixture.Create<int>())}"));
        var sut = _mocker.CreateInstance<DiscoveryUrlSubmitter>();

        // Act
        var act = () => sut.Submit(Result(youTube: url), new IndexingContext(),
            DiscoveryOptions() with { ClassificationSignals = vimeo });

        // Assert
        (await act.Should().ThrowAsync<InvalidOperationException>()).Which.Message.Should().Contain("curator");
        _films.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "An item classified as a film with no resolved non-podcast item stores nothing and fails with a readable reason rather than the adaptor's unknown-state error.")]
    public async Task classified_kind_that_stores_nothing_fails_with_reason()
    {
        // Arrange
        UseFlag(true);
        var url = SpotifyUrl();
        CategoriserReturns(url, new CategorisedItem(null, null, null, null, null, null, null, Service.Spotify));
        UseRealPipeline();
        var film = new SubmitClassificationSignals(url, MadeAsFilm: true);
        var sut = _mocker.CreateInstance<DiscoveryUrlSubmitter>();

        // Act
        var act = () => sut.Submit(Result(spotify: url), new IndexingContext(),
            DiscoveryOptions() with { ClassificationSignals = film });

        // Assert
        (await act.Should().ThrowAsync<InvalidOperationException>()).Which.Message.Should()
            .Contain("could be stored");
        _films.Should().BeEmpty();
    }


    [Fact(DisplayName =
        "Choosing an existing news report attaches the discovered URL to that exact report through DiscoveryUrlSubmitter and CatalogueParentSubmitter, even when URL matching would otherwise create a new report.")]
    public async Task selecting_an_existing_news_report_attaches_to_that_report()
    {
        // Arrange
        UseFlag(true);
        var url = YouTubeUrl();
        var orgId = _fixture.CreateGuid();
        var reportId = _fixture.CreateGuid();
        var org = new NewsOrganisation("Court TV") { Id = orgId };
        var report = new NewsReport("An existing report")
        {
            Id = reportId,
            NewsOrganisationId = orgId
        };
        _mocker.GetMock<ICatalogueParentLookup>()
            .Setup(x => x.FindById(CatalogueParentKind.NewsOrganisation, orgId))
            .ReturnsAsync(CatalogueParentMatch.For(org));
        _mocker.GetMock<INewsReportRepository>()
            .Setup(x => x.GetByNewsOrganisationId(orgId))
            .Returns(ToAsync(new[] { report }));
        _mocker.GetMock<INewsReportRepository>()
            .Setup(x => x.GetNewsReportWithETag(It.IsAny<Guid>(), It.IsAny<Guid>()))
            .ReturnsAsync(new ETagged<NewsReport>(report, "etag-1"));
        _mocker.GetMock<INewsReportRepository>()
            .Setup(x => x.TryReplace(It.IsAny<NewsReport>(), It.IsAny<string>()))
            .ReturnsAsync(true);
        _mocker.GetMock<IUrlCategoriser>()
            .Setup(c => c.Categorise(
                It.IsAny<RedditPodcastPoster.Models.Podcasts.Podcast>(),
                It.IsAny<IReadOnlyList<Episode>>(),
                url,
                It.IsAny<IndexingContext>(),
                It.IsAny<bool>(),
                It.IsAny<NonPodcastServiceItemMetaData?>(),
                It.IsAny<bool>()))
            .ReturnsAsync(new CategorisedItem(
                null, null, null, null, null,
                new CategorisedYouTubeItem(
                    "UCunmapped", _fixture.CreateYouTubeId(), "Court TV", "", "Court TV",
                    "An existing report", "", DateTime.UtcNow, TimeSpan.FromMinutes(8), url, false, null, null),
                null, Service.YouTube));
        var parentSubmitter = _mocker.CreateInstance<CatalogueParentSubmitter>();
        var sut = new DiscoveryUrlSubmitter(
            _mocker.Get<IEpisodeUrlRouter>(),
            _mocker.Get<IDiscoveryResultProcessor>(),
            parentSubmitter,
            _mocker.Get<ICatalogueParentLookup>(),
            _mocker.Get<ISubmitResultAdaptor>(),
            _mocker.Get<RedditPodcastPoster.Persistence.Abstractions.Repositories.IPodcastRepository>(),
            _mocker.Get<Microsoft.Extensions.Logging.ILogger<DiscoveryUrlSubmitter>>());
        var options = new SubmitOptions(
            null,
            true,
            CreationSource: EpisodeCreationSource.Discovery,
            ClassificationSignals: new SubmitClassificationSignals(url, News: true),
            Parent: new CatalogueParentTarget(CatalogueParentKind.NewsOrganisation, orgId),
            KindChoice: DiscoveryKindChoice.Select,
            SelectedKindKey: DiscoveryKindKeys.NewsReport(orgId, reportId),
            TargetNewsOrganisationId: orgId,
            TargetNewsReportId: reportId,
            EnforceLanguageGate: false);

        parentSubmitter.Should().BeOfType<CatalogueParentSubmitter>();

        // Act
        var result = await sut.Submit(Result(youTube: url), new IndexingContext(), options);

        // Assert
        result.State.Should().Be(DiscoverySubmitResultState.EnrichedEpisode);
        result.ContentKind.Should().Be(SubmitClassification.NewsReport);
        result.PlayableId.Should().Be(reportId);
        result.ParentId.Should().Be(orgId);
        result.Episode.Should().BeNull();
        report.Services.Should().ContainKey(ServiceKeys.YouTube);
        report.Services[ServiceKeys.YouTube].Url.Should().Be(url);
        report.YouTubeId.Should().NotBeNullOrWhiteSpace();
        _mocker.GetMock<INewsReportRepository>().Verify(
            x => x.TryReplace(It.Is<NewsReport>(r => r.Id == reportId), It.IsAny<string>()), Times.Once);
        _mocker.GetMock<INewsReportRepository>().Verify(x => x.Save(It.IsAny<NewsReport>()), Times.Never);
        _mocker.GetMock<IPodcastProcessor>().Verify(
            p => p.AddEpisodeToExistingPodcast(It.IsAny<CategorisedItem>()), Times.Never);
    }

    [Fact(DisplayName =
        "A curator-confirmed film stand-in takes its title from the discovery and does not use a Vimeo service link.")]
    public async Task confirmed_film_stand_in_is_not_labelled_vimeo()
    {
        // Arrange
        UseFlag(true);
        var url = SpotifyUrl();
        var title = "A discovered film title";
        CategoriserReturns(url, new CategorisedItem(null, null, null, null, null, null, null, Service.Spotify));
        UseRealPipeline();
        var sut = _mocker.CreateInstance<DiscoveryUrlSubmitter>();
        var discovery = Result(spotify: url);
        discovery.EpisodeName = title;
        var options = DiscoveryOptions() with
        {
            KindChoice = DiscoveryKindChoice.Select,
            SelectedKindKey = DiscoveryKindKeys.Film(Guid.NewGuid()),
            ClassificationSignals = new SubmitClassificationSignals(url, MadeAsFilm: true)
        };

        // Act
        var result = await sut.Submit(discovery, new IndexingContext(), options);

        // Assert
        var film = _films.Should().ContainSingle().Subject;
        film.Name.Should().Be(title);
        film.Services.Should().NotContainKey("vimeo");
        result.ContentKind.Should().Be(SubmitClassification.Film);
        result.PlayableId.Should().Be(film.Id);
    }

    [Fact(DisplayName =
        "A curator who selects an existing film for a discovered Spotify episode of a podcast show attaches the Spotify link to that film and creates no podcast episode and no second film, because a film that a show republishes is a copy of the film, not an episode (#1695).")]
    public async Task selected_existing_film_takes_the_spotify_link_and_creates_nothing_else()
    {
        // Arrange
        UseFlag(true);
        var url = SpotifyUrl();
        var existing = new Film(_fixture.CreateTitle())
        {
            Services = new Dictionary<string, ServiceLink>
            {
                [ServiceKeys.YouTube] = new() { Url = YouTubeUrl() }
            }
        };
        _films.Add(existing);
        _mocker.GetMock<IFilmRepository>()
            .Setup(x => x.GetFilmForUpdate(existing.Id))
            .ReturnsAsync(new FilmVersion(existing, "etag-1"));
        _mocker.GetMock<IFilmRepository>()
            .Setup(x => x.TryReplace(existing, "etag-1"))
            .ReturnsAsync(true);
        var spotifyEpisodeId = _fixture.CreateSpotifyId();
        CategoriserReturns(url, new CategorisedItem(
            null, null, null,
            new CategorisedSpotifyItem(
                _fixture.CreateSpotifyId(), spotifyEpisodeId, _fixture.CreateTitle(), _fixture.Create<string>(),
                _fixture.Create<string>(), _fixture.CreateTitle(), _fixture.Create<string>(),
                DomainTestFixture.UtcToday, _fixture.CreateDuration(), url, false, null),
            null, null, null, Service.Spotify));
        UseRealPipeline();
        var sut = _mocker.CreateInstance<DiscoveryUrlSubmitter>();
        var options = DiscoveryOptions() with
        {
            KindChoice = DiscoveryKindChoice.Select,
            SelectedKindKey = DiscoveryKindKeys.Film(existing.Id),
            ClassificationSignals = new SubmitClassificationSignals(url, MadeAsFilm: true),
            TargetFilmId = existing.Id
        };

        // Act
        var result = await sut.Submit(Result(spotify: url), new IndexingContext(), options);

        // Assert
        _films.Should().ContainSingle().Which.Should().BeSameAs(existing);
        existing.Services.Should().ContainKey(ServiceKeys.Spotify);
        existing.Services![ServiceKeys.Spotify].Url.Should().Be(url);
        existing.Services.Should().ContainKey(ServiceKeys.YouTube);
        result.Episode.Should().BeNull();
        result.ContentKind.Should().Be(SubmitClassification.Film);
        result.PlayableId.Should().Be(existing.Id);
        result.FilmSearchSource.Should().BeSameAs(existing);
        _mocker.GetMock<IFilmRepository>().Verify(x => x.Save(It.IsAny<Film>()), Times.Never);
        _mocker.GetMock<IFilmRepository>().Verify(x => x.TryReplace(existing, "etag-1"), Times.Once);
    }

    private Uri AppleUrl() =>
        new($"https://podcasts.apple.com/us/podcast/episode/id{_fixture.CreateAppleId()}");

    private Film ArrangeFilm(Dictionary<string, ServiceLink> services)
    {
        var film = new Film(_fixture.CreateTitle()) { Services = services };
        _films.Add(film);
        _mocker.GetMock<IFilmRepository>()
            .Setup(x => x.GetFilmForUpdate(film.Id))
            .ReturnsAsync(new FilmVersion(film, "etag-1"));
        _mocker.GetMock<IFilmRepository>()
            .Setup(x => x.TryReplace(film, "etag-1"))
            .ReturnsAsync(true);
        return film;
    }

    private void CategoriserReturnsSpotify(Uri url) =>
        CategoriserReturns(url, new CategorisedItem(
            null, null, null,
            new CategorisedSpotifyItem(
                _fixture.CreateSpotifyId(), _fixture.CreateSpotifyId(), _fixture.CreateTitle(),
                _fixture.Create<string>(), _fixture.Create<string>(), _fixture.CreateTitle(),
                _fixture.Create<string>(), DomainTestFixture.UtcToday, _fixture.CreateDuration(), url, false, null),
            null, null, null, Service.Spotify));

    private void CategoriserReturnsApple(Uri url) =>
        CategoriserReturns(url, new CategorisedItem(
            null, null, null, null,
            new CategorisedAppleItem(
                _fixture.CreateAppleId(), _fixture.CreateAppleId(), _fixture.CreateTitle(),
                _fixture.Create<string>(), _fixture.Create<string>(), _fixture.CreateTitle(),
                _fixture.Create<string>(), DomainTestFixture.UtcToday, _fixture.CreateDuration(), url, false, null),
            null, null, Service.Apple));

    private SubmitOptions SelectFilmOptions(Uri url, Film film, bool probe = false) =>
        DiscoveryOptions() with
        {
            KindChoice = DiscoveryKindChoice.Select,
            SelectedKindKey = DiscoveryKindKeys.Film(film.Id),
            ClassificationSignals = new SubmitClassificationSignals(url, MadeAsFilm: true),
            TargetFilmId = film.Id,
            LanguageProbe = probe
        };

    private void AssertNothingWritten(Film film, IReadOnlyDictionary<string, ServiceLink> servicesBefore)
    {
        film.Services.Should().BeEquivalentTo(servicesBefore);
        _films.Should().ContainSingle().Which.Should().BeSameAs(film);
        _mocker.GetMock<IFilmRepository>().Verify(x => x.Save(It.IsAny<Film>()), Times.Never);
        _mocker.GetMock<IFilmRepository>().Verify(x => x.TryReplace(It.IsAny<Film>(), It.IsAny<string>()), Times.Never);
        _mocker.GetMock<ICatalogueSubmitEnrichment>()
            .Verify(x => x.Enrich(It.IsAny<Film>(), It.IsAny<CategorisedItem>()), Times.Never);
    }

    [Fact(DisplayName =
        "Attaching a discovered Spotify episode to a film that already holds a different Spotify link is refused with the conflicting link in the message, and nothing is written (no film change, no new film, no enrichment), because a film holds one link per service and the curator decides (#1909, as Move to film #1522).")]
    public async Task attach_to_film_with_a_different_spotify_link_is_refused_and_writes_nothing()
    {
        // Arrange
        UseFlag(true);
        var url = SpotifyUrl();
        var heldUrl = SpotifyUrl();
        var film = ArrangeFilm(new Dictionary<string, ServiceLink> { [ServiceKeys.Spotify] = new() { Url = heldUrl } });
        var before = new Dictionary<string, ServiceLink> { [ServiceKeys.Spotify] = new() { Url = heldUrl } };
        CategoriserReturnsSpotify(url);
        UseRealPipeline();
        var sut = _mocker.CreateInstance<DiscoveryUrlSubmitter>();

        // Act
        var act = () => sut.Submit(Result(spotify: url), new IndexingContext(), SelectFilmOptions(url, film));

        // Assert
        var thrown = await act.Should().ThrowAsync<InvalidOperationException>();
        thrown.Which.Message.Should().Contain(heldUrl.ToString()).And.Contain(film.Name).And.Contain("spotify");
        AssertNothingWritten(film, before);
    }

    [Fact(DisplayName =
        "Attaching a discovered Apple episode to a film that already holds a different Apple link is refused with the conflicting link in the message, and nothing is written, because a film holds one link per service (#1909).")]
    public async Task attach_to_film_with_a_different_apple_link_is_refused_and_writes_nothing()
    {
        // Arrange
        UseFlag(true);
        var url = AppleUrl();
        var heldUrl = AppleUrl();
        var film = ArrangeFilm(new Dictionary<string, ServiceLink> { [ServiceKeys.Apple] = new() { Url = heldUrl } });
        var before = new Dictionary<string, ServiceLink> { [ServiceKeys.Apple] = new() { Url = heldUrl } };
        CategoriserReturnsApple(url);
        UseRealPipeline();
        var sut = _mocker.CreateInstance<DiscoveryUrlSubmitter>();

        // Act
        var act = () => sut.Submit(
            new DiscoveryResult { Id = Guid.NewGuid(), Urls = new DiscoveryResultUrls { Apple = url } },
            new IndexingContext(), SelectFilmOptions(url, film));

        // Assert
        var thrown = await act.Should().ThrowAsync<InvalidOperationException>();
        thrown.Which.Message.Should().Contain(heldUrl.ToString()).And.Contain("apple");
        AssertNothingWritten(film, before);
    }

    [Fact(DisplayName =
        "The language probe reports a different Spotify link on the chosen film as a film-link conflict carrying the service and both links, and writes nothing, so the curation preflight can answer 409 before any report is claimed (#1909).")]
    public async Task probe_reports_the_film_link_conflict_and_writes_nothing()
    {
        // Arrange
        UseFlag(true);
        var url = SpotifyUrl();
        var heldUrl = SpotifyUrl();
        var film = ArrangeFilm(new Dictionary<string, ServiceLink> { [ServiceKeys.Spotify] = new() { Url = heldUrl } });
        var before = new Dictionary<string, ServiceLink> { [ServiceKeys.Spotify] = new() { Url = heldUrl } };
        CategoriserReturnsSpotify(url);
        UseRealPipeline();
        var sut = _mocker.CreateInstance<DiscoveryUrlSubmitter>();

        // Act
        var result = await sut.Submit(Result(spotify: url), new IndexingContext(), SelectFilmOptions(url, film, true));

        // Assert
        var conflict = result.FilmServiceLinkConflict.Should().NotBeNull().And.Subject.As<FilmServiceLinkConflict>();
        conflict.Service.Should().Be(ServiceKeys.Spotify);
        conflict.FilmId.Should().Be(film.Id);
        conflict.FilmUrl.Should().Be(heldUrl);
        conflict.SubmittedUrl.Should().Be(url);
        AssertNothingWritten(film, before);
    }

    [Fact(DisplayName =
        "Attaching a discovered Spotify episode to a film that already holds that same Spotify link still attaches (no conflict), because the same link is not a differing link (#1909).")]
    public async Task attach_to_film_with_the_same_spotify_link_attaches()
    {
        // Arrange
        UseFlag(true);
        var url = SpotifyUrl();
        var film = ArrangeFilm(new Dictionary<string, ServiceLink> { [ServiceKeys.Spotify] = new() { Url = url } });
        CategoriserReturnsSpotify(url);
        UseRealPipeline();
        var sut = _mocker.CreateInstance<DiscoveryUrlSubmitter>();

        // Act
        var result = await sut.Submit(Result(spotify: url), new IndexingContext(), SelectFilmOptions(url, film));

        // Assert
        result.FilmServiceLinkConflict.Should().BeNull();
        result.PlayableId.Should().Be(film.Id);
        film.Services.Should().ContainKey(ServiceKeys.Spotify).WhoseValue.Url.Should().Be(url);
        _mocker.GetMock<IFilmRepository>().Verify(x => x.TryReplace(film, "etag-1"), Times.Once);
    }

    [Fact(DisplayName =
        "Attaching a discovered Spotify episode to a film that holds only an Apple link (it lacks a Spotify link) still attaches the Spotify link and keeps the Apple link, because a differing link means the same service with another url (#1909).")]
    public async Task attach_to_film_lacking_the_service_attaches()
    {
        // Arrange
        UseFlag(true);
        var url = SpotifyUrl();
        var appleUrl = AppleUrl();
        var film = ArrangeFilm(new Dictionary<string, ServiceLink> { [ServiceKeys.Apple] = new() { Url = appleUrl } });
        CategoriserReturnsSpotify(url);
        UseRealPipeline();
        var sut = _mocker.CreateInstance<DiscoveryUrlSubmitter>();

        // Act
        var result = await sut.Submit(Result(spotify: url), new IndexingContext(), SelectFilmOptions(url, film));

        // Assert
        result.FilmServiceLinkConflict.Should().BeNull();
        film.Services.Should().ContainKey(ServiceKeys.Spotify).WhoseValue.Url.Should().Be(url);
        film.Services.Should().ContainKey(ServiceKeys.Apple).WhoseValue.Url.Should().Be(appleUrl);
        _mocker.GetMock<IFilmRepository>().Verify(x => x.TryReplace(film, "etag-1"), Times.Once);
    }

    [Fact(DisplayName =
        "Attaching a discovered Spotify episode to a film that holds the same Spotify episode under another spelling (an ?si= query and an /intl-xx/ path) still attaches with no conflict, because a spelling difference is not a differing link (#1909).")]
    public async Task attach_to_film_with_the_same_spotify_episode_spelled_differently_attaches()
    {
        // Arrange
        UseFlag(true);
        var spotifyId = _fixture.CreateSpotifyId();
        var heldUrl = new Uri($"https://open.spotify.com/intl-gb/episode/{spotifyId}?si={_fixture.CreateSpotifyId()}");
        var url = new Uri($"https://open.spotify.com/episode/{spotifyId}");
        var film = ArrangeFilm(new Dictionary<string, ServiceLink> { [ServiceKeys.Spotify] = new() { Url = heldUrl } });
        CategoriserReturnsSpotify(url);
        UseRealPipeline();
        var sut = _mocker.CreateInstance<DiscoveryUrlSubmitter>();

        // Act
        var result = await sut.Submit(Result(spotify: url), new IndexingContext(), SelectFilmOptions(url, film));

        // Assert
        result.FilmServiceLinkConflict.Should().BeNull();
        result.PlayableId.Should().Be(film.Id);
        _mocker.GetMock<IFilmRepository>().Verify(x => x.TryReplace(film, "etag-1"), Times.Once);
    }

    [Fact(DisplayName =
        "Attaching a discovered Apple episode to a film that holds the same Apple episode under another storefront and title slug still attaches with no conflict, because the episode id (the i= query) is the identity, not the spelling (#1909).")]
    public async Task attach_to_film_with_the_same_apple_episode_spelled_differently_attaches()
    {
        // Arrange
        UseFlag(true);
        var showId = _fixture.CreateAppleId();
        var episodeId = _fixture.CreateAppleId();
        var heldUrl = new Uri($"https://podcasts.apple.com/gb/podcast/{_fixture.CreateTitle().Replace(' ', '-')}/id{showId}?i={episodeId}");
        var url = new Uri($"https://podcasts.apple.com/us/podcast/{_fixture.CreateTitle().Replace(' ', '-')}/id{showId}?i={episodeId}");
        var film = ArrangeFilm(new Dictionary<string, ServiceLink> { [ServiceKeys.Apple] = new() { Url = heldUrl } });
        CategoriserReturnsApple(url);
        UseRealPipeline();
        var sut = _mocker.CreateInstance<DiscoveryUrlSubmitter>();

        // Act
        var result = await sut.Submit(
            new DiscoveryResult { Id = Guid.NewGuid(), Urls = new DiscoveryResultUrls { Apple = url } },
            new IndexingContext(), SelectFilmOptions(url, film));

        // Assert
        result.FilmServiceLinkConflict.Should().BeNull();
        result.PlayableId.Should().Be(film.Id);
        _mocker.GetMock<IFilmRepository>().Verify(x => x.TryReplace(film, "etag-1"), Times.Once);
    }

    [Fact(DisplayName =
        "When the first save of the film fails and the re-read film now holds a different Spotify link, the attach is refused with that link and nothing more is written: TryReplace ran once, no Save, and the re-read film is unchanged (#1909).")]
    public async Task attach_to_film_that_gained_a_different_link_before_the_save_is_refused_after_the_reread()
    {
        // Arrange
        UseFlag(true);
        var url = SpotifyUrl();
        var gainedUrl = SpotifyUrl();
        var first = ArrangeFilm(new Dictionary<string, ServiceLink>());
        var reread = new Film(first.Name)
        {
            Id = first.Id,
            Services = new Dictionary<string, ServiceLink> { [ServiceKeys.Spotify] = new() { Url = gainedUrl } }
        };
        _mocker.GetMock<IFilmRepository>()
            .SetupSequence(x => x.GetFilmForUpdate(first.Id))
            .ReturnsAsync(new FilmVersion(first, "etag-1"))
            .ReturnsAsync(new FilmVersion(reread, "etag-2"));
        _mocker.GetMock<IFilmRepository>()
            .Setup(x => x.TryReplace(first, "etag-1"))
            .ReturnsAsync(false);
        CategoriserReturnsSpotify(url);
        UseRealPipeline();
        var sut = _mocker.CreateInstance<DiscoveryUrlSubmitter>();

        // Act
        var act = () => sut.Submit(Result(spotify: url), new IndexingContext(), SelectFilmOptions(url, first));

        // Assert
        var thrown = await act.Should().ThrowAsync<InvalidOperationException>();
        thrown.Which.Message.Should().Contain(gainedUrl.ToString());
        _mocker.GetMock<IFilmRepository>().Verify(x => x.TryReplace(It.IsAny<Film>(), It.IsAny<string>()), Times.Once);
        _mocker.GetMock<IFilmRepository>().Verify(x => x.Save(It.IsAny<Film>()), Times.Never);
        reread.Services.Should().ContainKey(ServiceKeys.Spotify).WhoseValue.Url.Should().Be(gainedUrl);
    }

    private static async IAsyncEnumerable<T> ToAsync<T>(IEnumerable<T> items)
    {
        foreach (var item in items)
        {
            yield return item;
        }

        await Task.CompletedTask;
    }
}
