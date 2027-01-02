using System.Linq.Expressions;
using AutoFixture;
using FluentAssertions;
using Microsoft.Extensions.Options;
using Moq;
using Moq.AutoMock;
using RedditPodcastPoster.Catalogue.Authority;
using RedditPodcastPoster.Models.Catalogue;
using RedditPodcastPoster.Models.ContentKinds;
using RedditPodcastPoster.Models.Episodes;
using RedditPodcastPoster.Models.News;
using RedditPodcastPoster.Models.Podcasts;
using RedditPodcastPoster.Models.StagedSubmissions;
using RedditPodcastPoster.Models.TvShows;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using RedditPodcastPoster.PodcastServices.Abstractions.Models;
using RedditPodcastPoster.UrlSubmission.Categorisation;
using RedditPodcastPoster.UrlSubmission.Languages;
using RedditPodcastPoster.UrlSubmission.Models;
using RedditPodcastPoster.UrlSubmission.Planning;
using RedditPodcastPoster.UrlSubmission.Services;
using RedditPodcastPoster.UrlSubmission.Staging;
using RedditPodcastPoster.UrlSubmission.Submitters;
using Xunit;
using Service = RedditPodcastPoster.Models.Podcasts.Service;

namespace RedditPodcastPoster.UrlSubmission.Tests.BusinessRules.UrlSubmission;

/// <summary>Stage, duplicates, get, list and discard of staged submissions (#1211 / S6).</summary>
public class StagedSubmissionServiceRules
{
    private const string EpisodeUrl = "https://open.spotify.com/episode/4abcXYZ?si=share";
    private static readonly Uri Url = new(EpisodeUrl);

    private readonly AutoMocker _mocker = new();
    private readonly Fixture _fixture = new();
    private readonly List<SubmitOptions> _submitCalls = [];

    public StagedSubmissionServiceRules()
    {
        _mocker.GetMock<IUrlCategoriser>()
            .Setup(x => x.Categorise(
                It.IsAny<Podcast?>(),
                It.IsAny<Uri>(),
                It.IsAny<IndexingContext>(),
                It.IsAny<bool>(),
                It.IsAny<NonPodcastServiceItemMetaData?>(),
                It.IsAny<bool>()))
            .ReturnsAsync(Categorised(null));
        _mocker.GetMock<IEpisodeUrlRouter>()
            .Setup(x => x.RouteByOwner(It.IsAny<Uri>(), It.IsAny<IndexingContext>()))
            .ReturnsAsync(new EpisodeUrlRoute(null, null, null));
        _mocker.GetMock<IStagedSubmissionClaimStore>()
            .Setup(x => x.TryClaim(It.IsAny<IReadOnlyCollection<string>>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);
        _mocker.GetMock<IStagedSubmissionRepository>()
            .Setup(x => x.Save(It.IsAny<StagedSubmission>()))
            .Returns(Task.CompletedTask);
        _mocker.GetMock<IStagedSubmissionRepository>()
            .Setup(x => x.GetActiveByNormalisedUrl(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns(AsyncItems<StagedSubmission>());
        _mocker.GetMock<IPodcastRepository>()
            .Setup(x => x.GetAllBy(It.IsAny<Expression<Func<Podcast, bool>>>()))
            .Returns(AsyncItems<Podcast>());
        _mocker.GetMock<ITvShowRepository>()
            .Setup(x => x.GetAllBy(It.IsAny<Expression<Func<TvShow, bool>>>()))
            .Returns(AsyncItems<TvShow>());
        _mocker.GetMock<INewsOrganisationRepository>()
            .Setup(x => x.GetAllBy(It.IsAny<Expression<Func<NewsOrganisation, bool>>>()))
            .Returns(AsyncItems<NewsOrganisation>());
        _mocker.GetMock<IUrlSubmitter>()
            .Setup(x => x.Submit(It.IsAny<Uri>(), It.IsAny<IndexingContext>(), It.IsAny<SubmitOptions>()))
            .Callback<Uri, IndexingContext, SubmitOptions>((_, _, options) => _submitCalls.Add(options))
            .ReturnsAsync(new SubmitResult(SubmitResultState.Enriched, SubmitResultState.None));
    }

    [Fact(DisplayName =
        "submitStaging is off by default, so the stage path runs the immediate submit unchanged")]
    public void SubmitStagingIsOffByDefault()
    {
        // Arrange
        var options = new SubmitStagingOptions();

        // Act
        var enabled = options.Enabled;

        // Assert
        enabled.Should().BeFalse();
        SubmitStagingOptions.SectionName.Should().Be("submitStaging");
    }

    [Fact(DisplayName =
        "with submitStaging off, stage runs the immediate submit with the caller's options and stages nothing")]
    public async Task FlagOffRunsImmediateSubmitAndStagesNothing()
    {
        // Arrange
        var sut = Sut(enabled: false);
        var options = new SubmitOptions(null, true);

        // Act
        var outcome = await sut.Stage(Url, Submitter(), new IndexingContext(), options);

        // Assert
        outcome.Kind.Should().Be(StageOutcomeKind.Immediate);
        _submitCalls.Should().ContainSingle().Which.Should().Be(options);
        _mocker.GetMock<IStagedSubmissionRepository>().Verify(x => x.Save(It.IsAny<StagedSubmission>()), Times.Never);
    }

    [Fact(DisplayName =
        "a staged submit saves only the staged document and returns its id, never the document")]
    public async Task StageReturnsOnlyTheStagedIdentifier()
    {
        // Arrange
        var planned = PlannedResult(_fixture.Create<string>());
        _mocker.GetMock<IUrlSubmitter>()
            .Setup(x => x.Submit(It.IsAny<Uri>(), It.IsAny<IndexingContext>(), It.IsAny<SubmitOptions>()))
            .Callback<Uri, IndexingContext, SubmitOptions>((_, _, options) => _submitCalls.Add(options))
            .ReturnsAsync(planned);
        var saved = new List<StagedSubmission>();
        _mocker.GetMock<IStagedSubmissionRepository>()
            .Setup(x => x.Save(It.IsAny<StagedSubmission>()))
            .Callback<StagedSubmission>(saved.Add)
            .Returns(Task.CompletedTask);
        var sut = Sut();

        // Act
        var outcome = await sut.Stage(Url, Submitter(), new IndexingContext(), new SubmitOptions(null, true));

        // Assert
        outcome.Kind.Should().Be(StageOutcomeKind.Staged);
        outcome.StagedSubmissionId.Should().Be(saved.Single().Id);
        _submitCalls.Should().ContainSingle().Which.PlanOnly.Should().BeTrue();
        saved.Single().State.Should().Be(StagedSubmissionState.Staged);
        saved.Single().NormalisedUrls.Should().ContainSingle().Which.Should().Be("https://open.spotify.com/episode/4abcXYZ");
    }

    [Fact(DisplayName =
        "a staged submit writes no catalogue row: the stage path applies no plan, and committing the same plan does write one")]
    public async Task StageWritesNoCatalogueRowsAndCommitDoes()
    {
        // Arrange
        var podcastStore = new List<Podcast>();
        var podcastRepository = _mocker.GetMock<IPodcastRepository>();
        podcastRepository.Setup(x => x.Save(It.IsAny<Podcast>()))
            .Callback<Podcast>(podcastStore.Add)
            .Returns(Task.CompletedTask);
        var podcast = _fixture.Create<Podcast>();
        var plan = SubmitPlan.Of(new SubmitPlanSavePodcast(podcast));
        _mocker.GetMock<IUrlSubmitter>()
            .Setup(x => x.Submit(It.IsAny<Uri>(), It.IsAny<IndexingContext>(), It.IsAny<SubmitOptions>()))
            .ReturnsAsync(new SubmitResult(SubmitResultState.None, SubmitResultState.None, Plan: plan));
        var stagedStore = new List<StagedSubmission>();
        _mocker.GetMock<IStagedSubmissionRepository>()
            .Setup(x => x.Save(It.IsAny<StagedSubmission>()))
            .Callback<StagedSubmission>(stagedStore.Add)
            .Returns(Task.CompletedTask);
        var sut = Sut();

        // Act
        var outcome = await sut.Stage(Url, Submitter(), new IndexingContext(), new SubmitOptions(null, true));
        var afterStage = podcastStore.Count;
        await new SubmitPlanCommitter(podcasts: podcastRepository.Object).Commit(plan);

        // Assert
        outcome.Kind.Should().Be(StageOutcomeKind.Staged);
        stagedStore.Should().ContainSingle();
        afterStage.Should().Be(0);
        podcastStore.Should().ContainSingle().Which.Should().BeSameAs(podcast);
    }

    [Fact(DisplayName =
        "a language gate hold is stored on the staged document with its code, name and each signal's field, label, excerpt and reason")]
    public async Task LanguageHoldIsStoredWithItsSignals()
    {
        // Arrange
        var code = _fixture.Create<string>();
        var name = _fixture.Create<string>();
        var signal = new CatalogueLanguageSignal(
            _fixture.Create<string>(), _fixture.Create<string>(), _fixture.Create<string>(), _fixture.Create<string>());
        _mocker.GetMock<IUrlSubmitter>()
            .Setup(x => x.Submit(It.IsAny<Uri>(), It.IsAny<IndexingContext>(), It.IsAny<SubmitOptions>()))
            .ReturnsAsync(new SubmitResult(
                SubmitResultState.None,
                SubmitResultState.None,
                LanguageHold: new CatalogueLanguageHold(code, name, [signal])));
        var stored = CaptureSaved();
        var sut = Sut();

        // Act
        var outcome = await sut.Stage(Url, Submitter(), new IndexingContext(), new SubmitOptions(null, true));

        // Assert
        outcome.Kind.Should().Be(StageOutcomeKind.Staged);
        var hold = stored().Scraped.Language!.Hold!;
        hold.Code.Should().Be(code);
        hold.Name.Should().Be(name);
        hold.Signals.Should().ContainSingle().Which.Should().BeEquivalentTo(new StagedSubmissionLanguageSignal
        {
            Field = signal.Field,
            Label = signal.Label,
            Excerpt = signal.Excerpt,
            Reason = signal.Reason
        });
    }

    [Fact(DisplayName =
        "an identity gate hold is stored on the staged document with its target, query and each candidate's key, title, year, kind, source, ids, urls and description")]
    public async Task IdentityHoldIsStoredWithItsCandidates()
    {
        // Arrange
        var candidate = new CatalogueAuthorityCandidate(
            Key: _fixture.Create<string>(),
            Title: _fixture.Create<string>(),
            Year: 2020,
            Kind: _fixture.Create<string>(),
            Source: _fixture.Create<string>(),
            TmdbId: 12,
            TvdbId: 34,
            PageUrl: new Uri("https://example.test/page"),
            ThumbnailUrl: new Uri("https://example.test/thumb.jpg"),
            Description: _fixture.Create<string>());
        var target = _fixture.Create<string>();
        var query = _fixture.Create<string>();
        _mocker.GetMock<IUrlSubmitter>()
            .Setup(x => x.Submit(It.IsAny<Uri>(), It.IsAny<IndexingContext>(), It.IsAny<SubmitOptions>()))
            .ReturnsAsync(new SubmitResult(
                SubmitResultState.None,
                SubmitResultState.None,
                IdentityHold: new CatalogueIdentityHold(target, query, [candidate])));
        var stored = CaptureSaved();
        var sut = Sut();

        // Act
        var outcome = await sut.Stage(Url, Submitter(), new IndexingContext(), new SubmitOptions(null, true));

        // Assert
        outcome.Kind.Should().Be(StageOutcomeKind.Staged);
        var identity = stored().Scraped.Identity!;
        identity.Target.Should().Be(target);
        identity.Query.Should().Be(query);
        identity.Candidates.Should().ContainSingle().Which.Should().BeEquivalentTo(new StagedSubmissionIdentityCandidate
        {
            Key = candidate.Key,
            Title = candidate.Title,
            Year = candidate.Year,
            Kind = candidate.Kind,
            Source = candidate.Source,
            TmdbId = candidate.TmdbId,
            TvdbId = candidate.TvdbId,
            PageUrl = candidate.PageUrl,
            ThumbnailUrl = candidate.ThumbnailUrl,
            Description = candidate.Description
        });
    }

    [Theory(DisplayName =
        "a supervised curator's submit that cannot be staged (it would enrich or already exists, or staging is off) is rejected and writes nothing")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SupervisedSubmitNeverPersists(bool enabled)
    {
        // Arrange
        var sut = Sut(enabled);
        var submitter = Submitter();
        submitter.Supervised = true;

        // Act
        var outcome = await sut.Stage(Url, submitter, new IndexingContext(), new SubmitOptions(null, true));

        // Assert
        outcome.Kind.Should().Be(StageOutcomeKind.Rejected);
        outcome.RejectionMessage.Should().Be(StagedSubmissionService.SupervisedNotStagedMessage);
        _submitCalls.Should().OnlyContain(o => o.PlanOnly);
        _mocker.GetMock<IStagedSubmissionRepository>().Verify(x => x.Save(It.IsAny<StagedSubmission>()), Times.Never);
    }

    [Fact(DisplayName =
        "an enrich or already-exists result has no plan, so it stays immediate and is not staged")]
    public async Task EnrichStaysImmediate()
    {
        // Arrange
        var sut = Sut();

        // Act
        var outcome = await sut.Stage(Url, Submitter(), new IndexingContext(), new SubmitOptions(null, true));

        // Assert
        outcome.Kind.Should().Be(StageOutcomeKind.Immediate);
        _submitCalls.Should().HaveCount(2);
        _submitCalls[0].PlanOnly.Should().BeTrue();
        _submitCalls[1].PlanOnly.Should().BeFalse();
        _mocker.GetMock<IStagedSubmissionRepository>().Verify(x => x.Save(It.IsAny<StagedSubmission>()), Times.Never);
    }

    [Fact(DisplayName =
        "a BBC /news/ page is rejected on the stage path before anything is categorised, staged or submitted")]
    public async Task BbcNewsPageIsRejected()
    {
        // Arrange
        var sut = Sut();

        // Act
        var outcome = await sut.Stage(
            new Uri("https://www.bbc.co.uk/news/articles/c0abcdef"),
            Submitter(),
            new IndexingContext(),
            new SubmitOptions(null, true));

        // Assert
        outcome.Kind.Should().Be(StageOutcomeKind.Rejected);
        outcome.RejectionMessage.Should().NotBeNullOrWhiteSpace();
        _submitCalls.Should().BeEmpty();
        _mocker.GetMock<IStagedSubmissionRepository>().Verify(x => x.Save(It.IsAny<StagedSubmission>()), Times.Never);
        _mocker.GetMock<IUrlCategoriser>().Verify(x => x.Categorise(
            It.IsAny<Podcast?>(), It.IsAny<Uri>(), It.IsAny<IndexingContext>(),
            It.IsAny<bool>(), It.IsAny<NonPodcastServiceItemMetaData?>(), It.IsAny<bool>()), Times.Never);
    }

    [Fact(DisplayName =
        "staging a link categorises and routes it once, and the PlanOnly submit reuses that categorisation and owner route (#1697)")]
    public async Task StageCategorisesOnceAndHandsTheResultToThePlan()
    {
        // Arrange
        var sut = Sut();

        // Act
        await sut.Stage(Url, Submitter(), new IndexingContext(), new SubmitOptions(null, true));

        // Assert
        _mocker.GetMock<IUrlCategoriser>().Verify(x => x.Categorise(
            It.IsAny<Podcast?>(), It.IsAny<Uri>(), It.IsAny<IndexingContext>(),
            It.IsAny<bool>(), It.IsAny<NonPodcastServiceItemMetaData?>(), It.IsAny<bool>()), Times.Once);
        _mocker.GetMock<IEpisodeUrlRouter>().Verify(x => x.RouteByOwner(It.IsAny<Uri>(), It.IsAny<IndexingContext>()), Times.Once);
        _submitCalls.Should().Contain(o => o.PlanOnly && o.Precomputed != null);
    }

    [Fact(DisplayName =
        "a staged submit with a parent target categorises without the owner's podcast and passes no precomputed pair, because the submitter sends it to the parent first (#1697)")]
    public async Task ParentTargetStageDoesNotUseTheOwnerRoute()
    {
        // Arrange
        var sut = Sut();
        var parent = new CatalogueParentTarget(default, Guid.NewGuid());

        // Act
        await sut.Stage(Url, Submitter(), new IndexingContext(), new SubmitOptions(null, true, Parent: parent));

        // Assert
        _mocker.GetMock<IUrlCategoriser>().Verify(x => x.Categorise(
            null, It.IsAny<Uri>(), It.IsAny<IndexingContext>(),
            It.IsAny<bool>(), It.IsAny<NonPodcastServiceItemMetaData?>(), It.IsAny<bool>()), Times.Once);
        _submitCalls.Should().OnlyContain(o => o.Precomputed == null);
    }


    [Fact(DisplayName =
        "a staged submit with an explicit podcast id categorises without the owner's podcast and passes no precomputed pair, so the submitter routes nothing it would not route unstaged (#1697)")]
    public async Task ExplicitPodcastStageDoesNotUseTheOwnerRoute()
    {
        // Arrange
        var sut = Sut();

        // Act
        await sut.Stage(Url, Submitter(), new IndexingContext(), new SubmitOptions(Guid.NewGuid(), true));

        // Assert
        _mocker.GetMock<IUrlCategoriser>().Verify(x => x.Categorise(
            null, It.IsAny<Uri>(), It.IsAny<IndexingContext>(),
            It.IsAny<bool>(), It.IsAny<NonPodcastServiceItemMetaData?>(), It.IsAny<bool>()), Times.Once);
        _submitCalls.Should().OnlyContain(o => o.Precomputed == null);
    }

    [Fact(DisplayName =
        "a Netflix series hub is rejected on the stage path by the guess, and nothing is staged")]
    public async Task NetflixSeriesHubIsRejected()
    {
        // Arrange
        var sut = Sut();

        // Act
        var outcome = await sut.Stage(
            new Uri("https://www.netflix.com/title/80000000"),
            Submitter(),
            new IndexingContext(),
            new SubmitOptions(null, true));

        // Assert
        outcome.Kind.Should().Be(StageOutcomeKind.Rejected);
        outcome.RejectionMessage.Should().Be(NetflixSeriesHubSubmitRejection.Message);
        _mocker.GetMock<IStagedSubmissionRepository>().Verify(x => x.Save(It.IsAny<StagedSubmission>()), Times.Never);
    }

    [Fact(DisplayName =
        "a Netflix /title/ page that is a standalone film is staged, not rejected as a series hub")]
    public async Task NetflixStandaloneFilmIsStaged()
    {
        // Arrange
        _mocker.GetMock<IUrlCategoriser>()
            .Setup(x => x.Categorise(
                It.IsAny<Podcast?>(),
                It.IsAny<Uri>(),
                It.IsAny<IndexingContext>(),
                It.IsAny<bool>(),
                It.IsAny<NonPodcastServiceItemMetaData?>(),
                It.IsAny<bool>()))
            .ReturnsAsync(Categorised(new ResolvedNonPodcastServiceItem(MadeAsFilm: true, Title: _fixture.Create<string>())));
        _mocker.GetMock<IUrlSubmitter>()
            .Setup(x => x.Submit(It.IsAny<Uri>(), It.IsAny<IndexingContext>(), It.IsAny<SubmitOptions>()))
            .ReturnsAsync(PlannedResult(_fixture.Create<string>()));
        var sut = Sut();

        // Act
        var outcome = await sut.Stage(
            new Uri("https://www.netflix.com/title/80000001"),
            Submitter(),
            new IndexingContext(),
            new SubmitOptions(null, true));

        // Assert
        outcome.Kind.Should().Be(StageOutcomeKind.Staged);
        outcome.RejectionMessage.Should().BeNull();
    }

    [Fact(DisplayName =
        "a parent that exists only by name is proposed as Existing, never stored as New")]
    public async Task ParentFoundOnlyByNameIsNotNew()
    {
        // Arrange
        var showName = _fixture.Create<string>();
        var existing = _fixture.Build<TvShow>().With(x => x.Name, showName).Create();
        _mocker.GetMock<ITvShowRepository>()
            .Setup(x => x.GetAllBy(It.IsAny<Expression<Func<TvShow, bool>>>()))
            .Returns(AsyncItems(existing));
        _mocker.GetMock<IUrlCategoriser>()
            .Setup(x => x.Categorise(
                It.IsAny<Podcast?>(),
                It.IsAny<Uri>(),
                It.IsAny<IndexingContext>(),
                It.IsAny<bool>(),
                It.IsAny<NonPodcastServiceItemMetaData?>(),
                It.IsAny<bool>()))
            .ReturnsAsync(Categorised(new ResolvedNonPodcastServiceItem(ShowName: showName)));
        _mocker.GetMock<IUrlSubmitter>()
            .Setup(x => x.Submit(It.IsAny<Uri>(), It.IsAny<IndexingContext>(), It.IsAny<SubmitOptions>()))
            .ReturnsAsync(PlannedResult(_fixture.Create<string>()));
        var stored = CaptureSaved();
        var sut = Sut();

        // Act
        await sut.Stage(Url, Submitter(), new IndexingContext(), new SubmitOptions(null, true));

        // Assert
        var parent = stored().ProposedParent!;
        parent.Mode.Should().Be(StagedSubmissionParentMode.Existing);
        parent.Kind.Should().Be(StagedSubmissionParentKind.TvShow);
        parent.Id.Should().Be(existing.Id);
    }

    [Fact(DisplayName =
        "a publisher that matches an existing news organisation is staged against that organisation as Existing")]
    public async Task PublisherMatchingNewsOrganisationIsProposedExisting()
    {
        // Arrange
        var publisher = _fixture.Create<string>();
        var organisation = _fixture.Build<NewsOrganisation>().With(x => x.Name, publisher).Create();
        _mocker.GetMock<INewsOrganisationRepository>()
            .Setup(x => x.GetAllBy(It.IsAny<Expression<Func<NewsOrganisation, bool>>>()))
            .Returns(AsyncItems(organisation));
        _mocker.GetMock<IUrlCategoriser>()
            .Setup(x => x.Categorise(
                It.IsAny<Podcast?>(),
                It.IsAny<Uri>(),
                It.IsAny<IndexingContext>(),
                It.IsAny<bool>(),
                It.IsAny<NonPodcastServiceItemMetaData?>(),
                It.IsAny<bool>()))
            .ReturnsAsync(Categorised(new ResolvedNonPodcastServiceItem(Publisher: publisher, Title: _fixture.Create<string>())));
        _mocker.GetMock<IUrlSubmitter>()
            .Setup(x => x.Submit(It.IsAny<Uri>(), It.IsAny<IndexingContext>(), It.IsAny<SubmitOptions>()))
            .ReturnsAsync(PlannedResult(_fixture.Create<string>()));
        var stored = CaptureSaved();
        var sut = Sut();

        // Act
        await sut.Stage(
            new Uri("https://news.example.test/report/1"),
            Submitter(),
            new IndexingContext(),
            new SubmitOptions(null, true));

        // Assert
        var parent = stored().ProposedParent!;
        parent.Mode.Should().Be(StagedSubmissionParentMode.Existing);
        parent.Kind.Should().Be(StagedSubmissionParentKind.NewsOrganisation);
        parent.Id.Should().Be(organisation.Id);
    }

    [Fact(DisplayName =
        "a second submit of the same URL by the same submitter returns the active staged item's id (idempotent) and writes nothing")]
    public async Task SameSubmitterDuplicateIsIdempotent()
    {
        // Arrange
        var submitter = Submitter();
        var existing = StagedItem(submitter.Subject, StagedSubmissionState.Staged);
        _mocker.GetMock<IStagedSubmissionRepository>()
            .Setup(x => x.GetActiveByNormalisedUrl(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns(AsyncItems(existing));
        var sut = Sut();

        // Act
        var outcome = await sut.Stage(Url, submitter, new IndexingContext(), new SubmitOptions(null, true));

        // Assert
        outcome.Kind.Should().Be(StageOutcomeKind.AlreadyStaged);
        outcome.StagedSubmissionId.Should().Be(existing.Id);
        _mocker.GetMock<IStagedSubmissionRepository>().Verify(x => x.Save(It.IsAny<StagedSubmission>()), Times.Never);
        _submitCalls.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "a duplicate of an active item staged by another submitter returns stagedByOther with the id only, not the other submitter")]
    public async Task OtherSubmitterDuplicateIsStagedByOther()
    {
        // Arrange
        var existing = StagedItem(_fixture.Create<string>(), StagedSubmissionState.AwaitingSupervisorReview);
        _mocker.GetMock<IStagedSubmissionRepository>()
            .Setup(x => x.GetActiveByNormalisedUrl(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns(AsyncItems(existing));
        var sut = Sut();

        // Act
        var outcome = await sut.Stage(Url, Submitter(), new IndexingContext(), new SubmitOptions(null, true));

        // Assert
        outcome.Kind.Should().Be(StageOutcomeKind.StagedByOther);
        outcome.StagedSubmissionId.Should().Be(existing.Id);
        _mocker.GetMock<IStagedSubmissionRepository>().Verify(x => x.Save(It.IsAny<StagedSubmission>()), Times.Never);
    }

    [Fact(DisplayName =
        "a URL is matched for duplicates by its normalised form, so a share-tracking parameter does not make a second staged item")]
    public async Task DuplicateLookupUsesNormalisedUrl()
    {
        // Arrange
        var sut = Sut();

        // Act
        await sut.Stage(
            new Uri("https://open.spotify.com/episode/4abcXYZ/?si=other&utm_source=x"),
            Submitter(),
            new IndexingContext(),
            new SubmitOptions(null, true));

        // Assert
        _mocker.GetMock<IStagedSubmissionRepository>().Verify(x => x.GetActiveByNormalisedUrl(
            "https://open.spotify.com/episode/4abcXYZ", It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact(DisplayName =
        "the normalised URL lower-cases scheme and host, keeps path case and a YouTube watch id, and drops share-tracking parameters, the fragment and a trailing slash")]
    public void NormaliserKeepsYouTubeIdAndDropsTracking()
    {
        // Arrange
        var youTube = new Uri("https://www.youtube.com/watch?v=abc123&si=zzz#t=10");
        var mixedCase = new Uri("HTTPS://WWW.Example.com/Path/Keeps/Case/");

        // Act
        var youTubeNormalised = StagedSubmissionUrlNormaliser.Normalise(youTube);
        var mixedCaseNormalised = StagedSubmissionUrlNormaliser.Normalise(mixedCase);

        // Assert
        youTubeNormalised.Should().Be("https://www.youtube.com/watch?v=abc123");
        mixedCaseNormalised.Should().Be("https://www.example.com/Path/Keeps/Case");
    }

    [Fact(DisplayName = "get returns the stored staged item by id, or null once it has been purged")]
    public async Task GetReturnsStoredItem()
    {
        // Arrange
        var item = StagedItem(_fixture.Create<string>(), StagedSubmissionState.Staged);
        _mocker.GetMock<IStagedSubmissionRepository>()
            .Setup(x => x.GetById(item.Id, It.IsAny<CancellationToken>())).ReturnsAsync(item);
        var sut = Sut();

        // Act
        var found = await sut.Get(item.Id);
        var purged = await sut.Get(_fixture.Create<Guid>());

        // Assert
        found.Should().BeSameAs(item);
        purged.Should().BeNull();
    }

    [Fact(DisplayName = "list of mine returns only the submitter's items, filtered by state when a state is given")]
    public async Task ListMineFiltersBySubmitterAndState()
    {
        // Arrange
        var subject = _fixture.Create<string>();
        var staged = StagedItem(subject, StagedSubmissionState.Staged);
        var discarded = StagedItem(subject, StagedSubmissionState.Discarded);
        _mocker.GetMock<IStagedSubmissionRepository>()
            .Setup(x => x.GetBySubmitter(subject, It.IsAny<CancellationToken>()))
            .Returns(AsyncItems(staged, discarded));
        var sut = Sut();

        // Act
        var all = await sut.List(state: null, submitterSubject: subject);
        var onlyStaged = await sut.List(StagedSubmissionState.Staged, subject);

        // Assert
        all.Should().HaveCount(2);
        onlyStaged.Should().ContainSingle().Which.Should().BeSameAs(staged);
    }

    [Fact(DisplayName =
        "list by state with no submitter reads the state index, not every item in the container")]
    public async Task ListByStateReadsTheStateIndex()
    {
        // Arrange
        var awaiting = StagedItem(_fixture.Create<string>(), StagedSubmissionState.AwaitingSupervisorReview);
        _mocker.GetMock<IStagedSubmissionRepository>()
            .Setup(x => x.GetByState(StagedSubmissionState.AwaitingSupervisorReview, It.IsAny<CancellationToken>()))
            .Returns(AsyncItems(awaiting));
        var sut = Sut();

        // Act
        var result = await sut.List(StagedSubmissionState.AwaitingSupervisorReview, submitterSubject: null);

        // Assert
        result.Should().ContainSingle().Which.Should().BeSameAs(awaiting);
        _mocker.GetMock<IStagedSubmissionRepository>().Verify(x => x.GetAll(), Times.Never);
    }

    [Fact(DisplayName = "discarding an active item records the trimmed reason, moves it to Discarded and keeps the 7-day finished ttl")]
    public async Task DiscardRecordsReasonAndFinishes()
    {
        // Arrange
        var subject = _fixture.Create<string>();
        var item = StagedItem(subject, StagedSubmissionState.Staged);
        item.ETag = "\"etag-1\"";
        _mocker.GetMock<IStagedSubmissionRepository>()
            .Setup(x => x.GetById(item.Id, It.IsAny<CancellationToken>())).ReturnsAsync(item);
        _mocker.GetMock<IStagedSubmissionRepository>()
            .Setup(x => x.TryReplace(item, "\"etag-1\"", It.IsAny<CancellationToken>()))
            .ReturnsAsync("\"etag-2\"");
        var sut = Sut();
        var reason = _fixture.Create<string>();

        // Act
        var outcome = await sut.Discard(item.Id, $"  {reason}  ", new StagedSubmissionActor(subject, false));

        // Assert
        outcome.Should().Be(DiscardOutcome.Discarded);
        item.State.Should().Be(StagedSubmissionState.Discarded);
        item.DiscardReason.Should().Be(reason);
        item.DiscardedBy.Should().Be(subject);
        StagedSubmissionTtl.SecondsFor(item.State).Should().Be(7 * 24 * 60 * 60);
    }

    [Theory(DisplayName = "a discard with no reason or a blank one succeeds and stores no reason (#2332)")]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task DiscardNeedsNoReason(string? reason)
    {
        // Arrange
        var subject = _fixture.Create<string>();
        var item = StagedItem(subject, StagedSubmissionState.Staged);
        item.ETag = _fixture.Create<string>();
        _mocker.GetMock<IStagedSubmissionRepository>()
            .Setup(x => x.GetById(item.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(item);
        _mocker.GetMock<IStagedSubmissionRepository>()
            .Setup(x => x.TryReplace(item, item.ETag!, It.IsAny<CancellationToken>()))
            .ReturnsAsync(_fixture.Create<string>());
        var sut = Sut();

        // Act
        var outcome = await sut.Discard(item.Id, reason, new StagedSubmissionActor(subject, false));

        // Assert
        outcome.Should().Be(DiscardOutcome.Discarded);
        item.State.Should().Be(StagedSubmissionState.Discarded);
        item.DiscardReason.Should().BeNull();
        item.DiscardedBy.Should().Be(subject);
    }

    [Fact(DisplayName = "discarding an item that is already committed or discarded is refused and changes nothing")]
    public async Task DiscardRefusesFinishedItem()
    {
        // Arrange
        var subject = _fixture.Create<string>();
        var committed = StagedItem(subject, StagedSubmissionState.Committed);
        committed.ETag = "\"etag-1\"";
        _mocker.GetMock<IStagedSubmissionRepository>()
            .Setup(x => x.GetById(committed.Id, It.IsAny<CancellationToken>())).ReturnsAsync(committed);
        var sut = Sut();

        // Act
        var outcome = await sut.Discard(committed.Id, _fixture.Create<string>(), new StagedSubmissionActor(subject, false));

        // Assert
        outcome.Should().Be(DiscardOutcome.AlreadyFinished);
        committed.State.Should().Be(StagedSubmissionState.Committed);
        _mocker.GetMock<IStagedSubmissionRepository>()
            .Verify(x => x.TryReplace(It.IsAny<StagedSubmission>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact(DisplayName = "discarding an unknown id reports not found")]
    public async Task DiscardUnknownIdIsNotFound()
    {
        // Arrange
        _mocker.GetMock<IStagedSubmissionRepository>()
            .Setup(x => x.GetById(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((StagedSubmission?)null);
        var sut = Sut();

        // Act
        var outcome = await sut.Discard(_fixture.Create<Guid>(), _fixture.Create<string>(), AnyActor());

        // Assert
        outcome.Should().Be(DiscardOutcome.NotFound);
    }

    [Fact(DisplayName = "discarding reports a conflict when the item changed concurrently, so the caller reads it again")]
    public async Task DiscardConflictWhenChangedConcurrently()
    {
        // Arrange
        var subject = _fixture.Create<string>();
        var item = StagedItem(subject, StagedSubmissionState.Staged);
        item.ETag = "\"etag-1\"";
        _mocker.GetMock<IStagedSubmissionRepository>()
            .Setup(x => x.GetById(item.Id, It.IsAny<CancellationToken>())).ReturnsAsync(item);
        _mocker.GetMock<IStagedSubmissionRepository>()
            .Setup(x => x.TryReplace(item, "\"etag-1\"", It.IsAny<CancellationToken>())).ReturnsAsync((string?)null);
        var sut = Sut();

        // Act
        var outcome = await sut.Discard(item.Id, _fixture.Create<string>(), new StagedSubmissionActor(subject, false));

        // Assert
        outcome.Should().Be(DiscardOutcome.Conflict);
    }

    private StagedSubmissionActor AnyActor() => new(_fixture.Create<string>(), false);

    [Fact(DisplayName = "a submitter cannot discard another subject's item: it is NotFound and nothing is written, so the item's existence is not revealed")]
    public async Task DiscardByAnotherSubmitterIsNotFound()
    {
        // Arrange
        var item = StagedItem(_fixture.Create<string>(), StagedSubmissionState.Staged);
        item.ETag = "\"etag-1\"";
        _mocker.GetMock<IStagedSubmissionRepository>()
            .Setup(x => x.GetById(item.Id, It.IsAny<CancellationToken>())).ReturnsAsync(item);
        var sut = Sut();
        var someoneElse = new StagedSubmissionActor(_fixture.Create<string>(), false);

        // Act
        var outcome = await sut.Discard(item.Id, _fixture.Create<string>(), someoneElse);

        // Assert
        outcome.Should().Be(DiscardOutcome.NotFound);
        item.State.Should().Be(StagedSubmissionState.Staged);
        item.DiscardedBy.Should().BeNull();
        _mocker.GetMock<IStagedSubmissionRepository>()
            .Verify(x => x.TryReplace(It.IsAny<StagedSubmission>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact(DisplayName = "a curator can discard another submitter's item, and the curator is recorded as who discarded it")]
    public async Task CuratorDiscardIsRecordedAsTheActor()
    {
        // Arrange
        var item = StagedItem(_fixture.Create<string>(), StagedSubmissionState.Staged);
        item.ETag = "\"etag-1\"";
        _mocker.GetMock<IStagedSubmissionRepository>()
            .Setup(x => x.GetById(item.Id, It.IsAny<CancellationToken>())).ReturnsAsync(item);
        _mocker.GetMock<IStagedSubmissionRepository>()
            .Setup(x => x.TryReplace(item, "\"etag-1\"", It.IsAny<CancellationToken>())).ReturnsAsync("\"etag-2\"");
        var sut = Sut();
        var curator = new StagedSubmissionActor(_fixture.Create<string>(), true);

        // Act
        var outcome = await sut.Discard(item.Id, _fixture.Create<string>(), curator);

        // Assert
        outcome.Should().Be(DiscardOutcome.Discarded);
        item.State.Should().Be(StagedSubmissionState.Discarded);
        item.DiscardedBy.Should().Be(curator.Subject);
    }

    [Fact(DisplayName = "an actor with a blank subject cannot discard, even as a curator: it is NotFound and nothing is written, because the discarder must be recordable")]
    public async Task DiscardByBlankSubjectIsNotFound()
    {
        // Arrange
        var item = StagedItem(_fixture.Create<string>(), StagedSubmissionState.Staged);
        item.ETag = "\"etag-1\"";
        _mocker.GetMock<IStagedSubmissionRepository>()
            .Setup(x => x.GetById(item.Id, It.IsAny<CancellationToken>())).ReturnsAsync(item);
        var sut = Sut();

        // Act
        var outcome = await sut.Discard(item.Id, _fixture.Create<string>(), new StagedSubmissionActor(" ", true));

        // Assert
        outcome.Should().Be(DiscardOutcome.NotFound);
        item.State.Should().Be(StagedSubmissionState.Staged);
        _mocker.GetMock<IStagedSubmissionRepository>()
            .Verify(x => x.TryReplace(It.IsAny<StagedSubmission>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact(DisplayName =
        "with submitStaging off a pending staged item can still be discarded and records the reason (#1844)")]
    public async Task FlagOffStillDiscardsAPendingItem()
    {
        // Arrange
        var subject = _fixture.Create<string>();
        var reason = _fixture.Create<string>();
        var item = StagedItem(subject, StagedSubmissionState.Staged);
        item.ETag = "\"etag-1\"";
        _mocker.GetMock<IStagedSubmissionRepository>()
            .Setup(x => x.GetById(item.Id, It.IsAny<CancellationToken>())).ReturnsAsync(item);
        _mocker.GetMock<IStagedSubmissionRepository>()
            .Setup(x => x.TryReplace(item, "\"etag-1\"", It.IsAny<CancellationToken>()))
            .ReturnsAsync("\"etag-2\"");
        var sut = Sut(enabled: false);

        // Act
        var outcome = await sut.Discard(item.Id, reason, new StagedSubmissionActor(subject, false));

        // Assert
        outcome.Should().Be(DiscardOutcome.Discarded);
        item.State.Should().Be(StagedSubmissionState.Discarded);
        item.DiscardReason.Should().Be(reason);
    }

    private static SubmitOptions KeepAsPodcast(bool stageOnly = false) =>
        new(null, true, StageOnly: stageOnly, KeepAsPodcast: true);

    private StagedSubmission ExistingItem(bool supervised, ContentKind kind = ContentKind.Episode)
    {
        var item = StagedItem(_fixture.Create<string>(), StagedSubmissionState.Staged);
        item.ETag = _fixture.Create<string>();
        item.Submitter.Supervised = supervised;
        item.Guess = new StagedSubmissionGuess { Kind = kind };
        var repository = _mocker.GetMock<IStagedSubmissionRepository>();
        repository.Setup(x => x.GetActiveByNormalisedUrl(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns(() => AsyncItems(item));
        repository.Setup(x => x.GetById(item.Id, It.IsAny<CancellationToken>())).ReturnsAsync(item);
        repository.Setup(x => x.TryReplace(item, item.ETag, It.IsAny<CancellationToken>()))
            .ReturnsAsync(_fixture.Create<string>());
        return item;
    }

    [Theory(DisplayName =
        "\"Keep as podcast\" given on a discovery accept is saved on the staged podcast episode's choices, for a curator and for a supervised submitter's pick (#2284)")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task KeepAsPodcastIsSavedOnTheStagedItem(bool supervised)
    {
        // Arrange
        _mocker.GetMock<IUrlSubmitter>()
            .Setup(x => x.Submit(It.IsAny<Uri>(), It.IsAny<IndexingContext>(), It.IsAny<SubmitOptions>()))
            .ReturnsAsync(PlannedResult(_fixture.Create<string>()));
        var stored = CaptureSaved();
        var sut = Sut();

        // Act
        await sut.StageDiscovery(_fixture.Create<Guid>(), DiscoveryUrls,
            supervised ? SupervisedSubmitter() : Submitter(), new IndexingContext(), KeepAsPodcast(supervised));

        // Assert
        stored().Choices!.KeepAsPodcast.Should().BeTrue();
    }

    [Fact(DisplayName = "a discovery accept without a \"Keep as podcast\" answer stages an item with no choices (#2284)")]
    public async Task NoAnswerStagesNoChoices()
    {
        // Arrange
        _mocker.GetMock<IUrlSubmitter>()
            .Setup(x => x.Submit(It.IsAny<Uri>(), It.IsAny<IndexingContext>(), It.IsAny<SubmitOptions>()))
            .ReturnsAsync(PlannedResult(_fixture.Create<string>()));
        var stored = CaptureSaved();
        var sut = Sut();

        // Act
        await sut.StageDiscovery(_fixture.Create<Guid>(), DiscoveryUrls, Submitter(), new IndexingContext(),
            new SubmitOptions(null, true));

        // Assert
        stored().Choices.Should().BeNull();
    }

    [Fact(DisplayName =
        "a curator's \"Keep as podcast\" for a link that is already staged is added to that item's choices, keeping the others (#2284)")]
    public async Task KeepAsPodcastIsAddedToTheExistingItem()
    {
        // Arrange
        var item = ExistingItem(supervised: false);
        var term = _fixture.Create<string>();
        item.Choices = new StagedSubmissionChoices { SearchTerms = [term] };
        var etag = item.ETag!;
        var sut = Sut();

        // Act
        await sut.StageDiscovery(_fixture.Create<Guid>(), DiscoveryUrls, Submitter(), new IndexingContext(),
            KeepAsPodcast());

        // Assert
        item.Choices!.KeepAsPodcast.Should().BeTrue();
        item.Choices.SearchTerms.Should().Equal(term);
        _mocker.GetMock<IStagedSubmissionRepository>()
            .Verify(x => x.TryReplace(item, etag, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Theory(DisplayName =
        "\"Keep as podcast\" does not change an existing item that is a supervised submitter's or not a podcast episode, nor does a supervised submitter's answer change any existing item (#2284)")]
    [InlineData(false, true, ContentKind.Episode)]
    [InlineData(false, false, ContentKind.NewsReport)]
    [InlineData(true, false, ContentKind.Episode)]
    public async Task KeepAsPodcastLeavesOtherItemsAlone(bool supervisedActor, bool supervisedItem, ContentKind kind)
    {
        // Arrange
        var item = ExistingItem(supervisedItem, kind);
        var sut = Sut();

        // Act
        await sut.StageDiscovery(_fixture.Create<Guid>(), DiscoveryUrls,
            supervisedActor ? SupervisedSubmitter() : Submitter(), new IndexingContext(),
            KeepAsPodcast(supervisedActor));

        // Assert
        item.Choices.Should().BeNull();
        _mocker.GetMock<IStagedSubmissionRepository>().Verify(
            x => x.TryReplace(It.IsAny<StagedSubmission>(), It.IsAny<string>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    private StagedSubmissionService Sut(bool enabled = true)
    {
        _mocker.Use<IOptions<SubmitStagingOptions>>(Options.Create(new SubmitStagingOptions { Enabled = enabled }));
        return _mocker.CreateInstance<StagedSubmissionService>();
    }

    private Func<StagedSubmission> CaptureSaved()
    {
        StagedSubmission? saved = null;
        _mocker.GetMock<IStagedSubmissionRepository>()
            .Setup(x => x.Save(It.IsAny<StagedSubmission>()))
            .Callback<StagedSubmission>(item => saved = item)
            .Returns(Task.CompletedTask);
        return () => saved ?? throw new InvalidOperationException("Nothing was staged.");
    }

    private static CategorisedItem Categorised(ResolvedNonPodcastServiceItem? resolved) =>
        new(null, null, null, null, null, null, resolved, Service.Other);

    private static readonly Uri[] DiscoveryUrls =
    [
        new("https://open.spotify.com/episode/4abcXYZ?si=share"),
        new("https://podcasts.apple.com/gb/podcast/some-show/id123456?i=1000700000001"),
        new("https://www.youtube.com/watch?v=abcdefghijk")
    ];

    [Fact(DisplayName =
        "staging a discovery result puts every one of its URLs on one document with source Discovery and the discovery result id, and saves nothing else")]
    public async Task StageDiscoveryKeepsAllUrlsOnOneDocument()
    {
        // Arrange
        _mocker.GetMock<IUrlSubmitter>()
            .Setup(x => x.Submit(It.IsAny<Uri>(), It.IsAny<IndexingContext>(), It.IsAny<SubmitOptions>()))
            .ReturnsAsync(PlannedResult(_fixture.Create<string>()));
        var saved = new List<StagedSubmission>();
        _mocker.GetMock<IStagedSubmissionRepository>()
            .Setup(x => x.Save(It.IsAny<StagedSubmission>()))
            .Callback<StagedSubmission>(saved.Add)
            .Returns(Task.CompletedTask);
        var sut = Sut();
        var resultId = _fixture.Create<Guid>();

        // Act
        var outcome = await sut.StageDiscovery(resultId, DiscoveryUrls, Submitter(), new IndexingContext(),
            new SubmitOptions(null, true));

        // Assert
        outcome.Kind.Should().Be(StageOutcomeKind.Staged);
        var document = saved.Should().ContainSingle().Subject;
        document.Source.Should().Be(StagedSubmissionSource.Discovery);
        document.DiscoveryResultId.Should().Be(resultId);
        document.SubmittedUrl.Should().Be(DiscoveryUrls[0]);
        document.NormalisedUrls.Should().HaveCount(3);
    }

    [Fact(DisplayName =
        "staging a discovery result is a duplicate when an active staged item already holds any one of its URLs, and writes nothing")]
    public async Task StageDiscoveryDetectsADuplicateOnAnyUrl()
    {
        // Arrange
        var held = StagedItem(_fixture.Create<string>(), StagedSubmissionState.Staged);
        _mocker.GetMock<IStagedSubmissionRepository>()
            .Setup(x => x.GetActiveByNormalisedUrl(
                It.Is<string>(u => u.Contains("podcasts.apple.com")), It.IsAny<CancellationToken>()))
            .Returns(AsyncItems(held));
        var sut = Sut();
        var submitter = Submitter();

        // Act
        var outcome = await sut.StageDiscovery(_fixture.Create<Guid>(), DiscoveryUrls, submitter,
            new IndexingContext(), new SubmitOptions(null, true));

        // Assert
        outcome.Kind.Should().Be(StageOutcomeKind.StagedByOther);
        outcome.StagedSubmissionId.Should().Be(held.Id);
        _mocker.GetMock<IStagedSubmissionRepository>().Verify(x => x.Save(It.IsAny<StagedSubmission>()), Times.Never);
    }

    [Theory(DisplayName =
        "a supervised submitter's stage-only pick is discarded only by one of their supervisors or an admin")]
    [InlineData(true, true, false, DiscardOutcome.Discarded)]
    [InlineData(false, true, true, DiscardOutcome.Discarded)]
    [InlineData(false, true, false, DiscardOutcome.NotPermitted)]
    [InlineData(true, false, false, DiscardOutcome.NotPermitted)]
    public async Task StageOnlyPickIsDiscardedByItsSupervisor(
        bool named, bool isSupervisor, bool isAdmin, DiscardOutcome expected)
    {
        // Arrange
        var actorSubject = _fixture.Create<string>();
        var item = StagedItem(_fixture.Create<string>(), StagedSubmissionState.Staged);
        item.SupervisorCreates = true;
        item.Submitter.SupervisorSubjects = [named ? actorSubject : _fixture.Create<string>()];
        item.ETag = _fixture.Create<string>();
        var repository = _mocker.GetMock<IStagedSubmissionRepository>();
        repository.Setup(x => x.GetById(item.Id, It.IsAny<CancellationToken>())).ReturnsAsync(item);
        repository.Setup(x => x.TryReplace(item, item.ETag, It.IsAny<CancellationToken>()))
            .ReturnsAsync(_fixture.Create<string>());
        var sut = Sut();

        // Act
        var outcome = await sut.Discard(item.Id, _fixture.Create<string>(),
            new StagedSubmissionActor(actorSubject, true, isSupervisor, isAdmin));

        // Assert
        outcome.Should().Be(expected);
    }

    private static SubmitOptions StageOnly(StagedSubmitterNotes? notes = null) =>
        new(null, true, StageOnly: true, SubmitterNotes: notes);

    private StagedSubmissionSubmitter SupervisedSubmitter() => new()
    {
        Subject = _fixture.Create<string>(), Permission = "curate:supervised", Supervised = true
    };

    [Fact(DisplayName =
        "a stage-only discovery pick whose link would only enrich a stored episode stages nothing and never runs the persisting submit")]
    public async Task StageOnlyPickNeverEnrichesTheCatalogue()
    {
        // Arrange
        var sut = Sut();

        // Act
        var outcome = await sut.StageDiscovery(_fixture.Create<Guid>(), DiscoveryUrls, SupervisedSubmitter(),
            new IndexingContext(), StageOnly());

        // Assert
        outcome.Kind.Should().Be(StageOutcomeKind.AlreadyInCatalogue);
        _submitCalls.Should().OnlyContain(x => x.PlanOnly);
        _mocker.GetMock<IStagedSubmissionRepository>().Verify(x => x.Save(It.IsAny<StagedSubmission>()), Times.Never);
    }

    [Fact(DisplayName =
        "a stage-only discovery pick is staged with the submitter's notes and marked for its supervisor to create")]
    public async Task StageOnlyPickCarriesNotesAndSupervisorMarker()
    {
        // Arrange
        _mocker.GetMock<IUrlSubmitter>()
            .Setup(x => x.Submit(It.IsAny<Uri>(), It.IsAny<IndexingContext>(), It.IsAny<SubmitOptions>()))
            .ReturnsAsync(PlannedResult(_fixture.Create<string>()));
        var stored = CaptureSaved();
        var notes = new StagedSubmitterNotes { SubmissionNote = _fixture.Create<string>() };
        var sut = Sut();

        // Act
        var outcome = await sut.StageDiscovery(_fixture.Create<Guid>(), DiscoveryUrls, SupervisedSubmitter(),
            new IndexingContext(), StageOnly(notes));

        // Assert
        outcome.Kind.Should().Be(StageOutcomeKind.Staged);
        stored().SupervisorCreates.Should().BeTrue();
        stored().SubmitterNotes.Should().BeSameAs(notes);
    }

    [Fact(DisplayName =
        "with submitStaging off, staging a discovery result is the immediate submit of its first URL and stages nothing")]
    public async Task StageDiscoveryWithFlagOffIsTheImmediateSubmit()
    {
        // Arrange
        var sut = Sut(enabled: false);

        // Act
        var outcome = await sut.StageDiscovery(_fixture.Create<Guid>(), DiscoveryUrls, Submitter(),
            new IndexingContext(), new SubmitOptions(null, true));

        // Assert
        outcome.Kind.Should().Be(StageOutcomeKind.Immediate);
        _mocker.GetMock<IUrlSubmitter>().Verify(
            x => x.Submit(DiscoveryUrls[0], It.IsAny<IndexingContext>(), It.IsAny<SubmitOptions>()), Times.Once);
        _mocker.GetMock<IStagedSubmissionRepository>().Verify(x => x.Save(It.IsAny<StagedSubmission>()), Times.Never);
    }

    [Fact(DisplayName = "staging a discovery result with no URLs is refused as an argument error")]
    public async Task StageDiscoveryNeedsAUrl()
    {
        // Arrange
        var sut = Sut();

        // Act
        var act = () => sut.StageDiscovery(_fixture.Create<Guid>(), [], Submitter(), new IndexingContext(),
            new SubmitOptions(null, true));

        // Assert
        await act.Should().ThrowAsync<ArgumentException>();
    }

    private void ClaimResult(bool won) =>
        _mocker.GetMock<IStagedSubmissionClaimStore>()
            .Setup(x => x.TryClaim(It.IsAny<IReadOnlyCollection<string>>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(won);

    [Fact(DisplayName =
        "When the claim on the link is held by a concurrent stage, the call returns the item that call staged and saves nothing, so one link never gets two staged items (#1698).")]
    public async Task lost_claim_returns_the_concurrent_item()
    {
        // Arrange
        var subject = _fixture.Create<string>();
        var other = StagedItem(subject, StagedSubmissionState.Staged);
        ClaimResult(false);
        _mocker.GetMock<IStagedSubmissionRepository>()
            .SetupSequence(x => x.GetActiveByNormalisedUrl(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns(AsyncItems<StagedSubmission>())
            .Returns(AsyncItems(other));
        _mocker.GetMock<IUrlSubmitter>()
            .Setup(x => x.Submit(It.IsAny<Uri>(), It.IsAny<IndexingContext>(), It.IsAny<SubmitOptions>()))
            .ReturnsAsync(PlannedResult("t"));
        var sut = Sut();

        // Act
        var outcome = await sut.Stage(Url, new StagedSubmissionSubmitter { Subject = subject, Permission = "curate" },
            new IndexingContext(), new SubmitOptions(null, true));

        // Assert
        outcome.Kind.Should().Be(StageOutcomeKind.AlreadyStaged);
        outcome.StagedSubmissionId.Should().Be(other.Id);
        _mocker.GetMock<IStagedSubmissionRepository>().Verify(x => x.Save(It.IsAny<StagedSubmission>()), Times.Never);
    }

    [Fact(DisplayName =
        "When the claim is held and no staged item exists yet, the call is rejected as busy rather than staging a second item.")]
    public async Task lost_claim_with_nothing_found_is_busy()
    {
        // Arrange
        ClaimResult(false);
        _mocker.GetMock<IUrlSubmitter>()
            .Setup(x => x.Submit(It.IsAny<Uri>(), It.IsAny<IndexingContext>(), It.IsAny<SubmitOptions>()))
            .ReturnsAsync(PlannedResult("t"));
        var sut = Sut();

        // Act
        var outcome = await sut.Stage(Url, Submitter(), new IndexingContext(), new SubmitOptions(null, true));

        // Assert
        outcome.Kind.Should().Be(StageOutcomeKind.Rejected);
        _mocker.GetMock<IStagedSubmissionRepository>().Verify(x => x.Save(It.IsAny<StagedSubmission>()), Times.Never);
    }

    [Fact(DisplayName =
        "After winning the claim the service looks again, and an item staged by a concurrent call between the first look and the claim is returned instead of saving a duplicate.")]
    public async Task item_staged_between_look_and_claim_is_returned()
    {
        // Arrange
        var subject = _fixture.Create<string>();
        var raced = StagedItem(subject, StagedSubmissionState.Staged);
        _mocker.GetMock<IStagedSubmissionRepository>()
            .SetupSequence(x => x.GetActiveByNormalisedUrl(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns(AsyncItems<StagedSubmission>())
            .Returns(AsyncItems(raced));
        _mocker.GetMock<IUrlSubmitter>()
            .Setup(x => x.Submit(It.IsAny<Uri>(), It.IsAny<IndexingContext>(), It.IsAny<SubmitOptions>()))
            .ReturnsAsync(PlannedResult("t"));
        var sut = Sut();

        // Act
        var outcome = await sut.Stage(Url, new StagedSubmissionSubmitter { Subject = subject, Permission = "curate" },
            new IndexingContext(), new SubmitOptions(null, true));

        // Assert
        outcome.StagedSubmissionId.Should().Be(raced.Id);
        _mocker.GetMock<IStagedSubmissionRepository>().Verify(x => x.Save(It.IsAny<StagedSubmission>()), Times.Never);
        _mocker.GetMock<IStagedSubmissionClaimStore>().Verify(x => x.Release(
            It.IsAny<IReadOnlyCollection<string>>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact(DisplayName =
        "A claim made for a staged item that fails to save is released, so the link can be staged again at once.")]
    public async Task failed_save_releases_the_claim()
    {
        // Arrange
        _mocker.GetMock<IStagedSubmissionRepository>()
            .Setup(x => x.Save(It.IsAny<StagedSubmission>()))
            .ThrowsAsync(new InvalidOperationException("synthetic"));
        _mocker.GetMock<IUrlSubmitter>()
            .Setup(x => x.Submit(It.IsAny<Uri>(), It.IsAny<IndexingContext>(), It.IsAny<SubmitOptions>()))
            .ReturnsAsync(PlannedResult("t"));
        var sut = Sut();

        // Act
        var act = () => sut.Stage(Url, Submitter(), new IndexingContext(), new SubmitOptions(null, true));

        // Assert
        await act.Should().ThrowAsync<InvalidOperationException>();
        _mocker.GetMock<IStagedSubmissionClaimStore>().Verify(x => x.Release(
            It.IsAny<IReadOnlyCollection<string>>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact(DisplayName =
        "A successful stage releases its claim after the save, so discarding and re-staging the link is not refused for the rest of the lease.")]
    public async Task successful_stage_releases_the_claim_after_saving()
    {
        // Arrange
        var order = new List<string>();
        _mocker.GetMock<IStagedSubmissionRepository>()
            .Setup(x => x.Save(It.IsAny<StagedSubmission>()))
            .Callback<StagedSubmission>(_ => order.Add("save"))
            .Returns(Task.CompletedTask);
        _mocker.GetMock<IStagedSubmissionClaimStore>()
            .Setup(x => x.Release(It.IsAny<IReadOnlyCollection<string>>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .Callback(() => order.Add("release"))
            .Returns(Task.CompletedTask);
        _mocker.GetMock<IUrlSubmitter>()
            .Setup(x => x.Submit(It.IsAny<Uri>(), It.IsAny<IndexingContext>(), It.IsAny<SubmitOptions>()))
            .ReturnsAsync(PlannedResult("t"));
        var sut = Sut();

        // Act
        var outcome = await sut.Stage(Url, Submitter(), new IndexingContext(), new SubmitOptions(null, true));

        // Assert
        outcome.Kind.Should().Be(StageOutcomeKind.Staged);
        order.Should().Equal("save", "release");
    }

    [Fact(DisplayName =
        "Staging a discovery result claims every one of its normalised URLs for the new staged id, so a concurrent stage of any of them is excluded.")]
    public async Task discovery_set_claims_all_urls()
    {
        // Arrange
        IReadOnlyCollection<string>? claimed = null;
        Guid claimedFor = default;
        _mocker.GetMock<IStagedSubmissionClaimStore>()
            .Setup(x => x.TryClaim(It.IsAny<IReadOnlyCollection<string>>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .Callback<IReadOnlyCollection<string>, Guid, CancellationToken>((urls, id, _) =>
            {
                claimed = urls;
                claimedFor = id;
            })
            .ReturnsAsync(true);
        _mocker.GetMock<IUrlSubmitter>()
            .Setup(x => x.Submit(It.IsAny<Uri>(), It.IsAny<IndexingContext>(), It.IsAny<SubmitOptions>()))
            .ReturnsAsync(PlannedResult("t"));
        var sut = Sut();

        // Act
        var outcome = await sut.StageDiscovery(_fixture.Create<Guid>(), DiscoveryUrls, Submitter(), new IndexingContext(),
            new SubmitOptions(null, true));

        // Assert
        claimed.Should().BeEquivalentTo(DiscoveryUrls.Select(StagedSubmissionUrlNormaliser.Normalise));
        claimedFor.Should().Be(outcome.StagedSubmissionId!.Value);
    }

    [Fact(DisplayName =
        "With submitStaging off the claim store is never touched, so the immediate path costs no claim reads or writes.")]
    public async Task flag_off_never_touches_the_claim_store()
    {
        // Arrange
        _mocker.GetMock<IUrlSubmitter>()
            .Setup(x => x.Submit(It.IsAny<Uri>(), It.IsAny<IndexingContext>(), It.IsAny<SubmitOptions>()))
            .ReturnsAsync(PlannedResult("t"));
        var sut = Sut(enabled: false);

        // Act
        await sut.Stage(Url, Submitter(), new IndexingContext(), new SubmitOptions(null, true));

        // Assert
        _mocker.GetMock<IStagedSubmissionClaimStore>().VerifyNoOtherCalls();
    }

    [Fact(DisplayName =
        "A staged outcome carries the stored guess (kind and confidence) so the submit response needs no second read, and an unrecognised Spotify owner is staged as Episode with Medium confidence (Jon's rule, #1813).")]
    public async Task staged_outcome_carries_the_guess_for_an_unrecognised_platform_owner()
    {
        // Arrange
        _mocker.GetMock<IUrlSubmitter>()
            .Setup(x => x.Submit(It.IsAny<Uri>(), It.IsAny<IndexingContext>(), It.IsAny<SubmitOptions>()))
            .ReturnsAsync(PlannedResult(_fixture.Create<string>()));
        var sut = Sut();

        // Act
        var outcome = await sut.Stage(Url, Submitter(), new IndexingContext(), new SubmitOptions(null, true));

        // Assert
        outcome.Kind.Should().Be(StageOutcomeKind.Staged);
        outcome.Guess.Should().NotBeNull();
        outcome.Guess!.Kind.Should().Be(ContentKind.Episode);
        outcome.Guess.Confidence.Should().Be(StagedSubmissionConfidence.Medium);
    }

    [Fact(DisplayName =
        "A link with no signals at all is staged as Episode with Low confidence, and the staged outcome says so (Jon's rule, #1813).")]
    public async Task staged_outcome_carries_episode_low_when_there_are_no_signals()
    {
        // Arrange
        _mocker.GetMock<IUrlSubmitter>()
            .Setup(x => x.Submit(It.IsAny<Uri>(), It.IsAny<IndexingContext>(), It.IsAny<SubmitOptions>()))
            .ReturnsAsync(PlannedResult(_fixture.Create<string>()));
        var sut = Sut();

        // Act
        var outcome = await sut.Stage(
            new Uri($"https://example.com/{_fixture.Create<Guid>()}"),
            Submitter(),
            new IndexingContext(),
            new SubmitOptions(null, true));

        // Assert
        outcome.Kind.Should().Be(StageOutcomeKind.Staged);
        outcome.Guess!.Kind.Should().Be(ContentKind.Episode);
        outcome.Guess.Confidence.Should().Be(StagedSubmissionConfidence.Low);
    }

    [Fact(DisplayName =
        "A repeat stage by the same submitter returns AlreadyStaged with the same id and the stored guess, and another submitter gets StagedByOther with the same id and guess (#1813).")]
    public async Task duplicate_outcomes_carry_the_existing_items_guess()
    {
        // Arrange
        var subject = _fixture.Create<string>();
        var item = StagedItem(subject, StagedSubmissionState.Staged);
        item.Guess = new StagedSubmissionGuess { Kind = ContentKind.NewsReport, Confidence = StagedSubmissionConfidence.High };
        _mocker.GetMock<IStagedSubmissionRepository>()
            .Setup(x => x.GetActiveByNormalisedUrl(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns(() => AsyncItems(item));
        var sut = Sut();

        // Act
        var same = await sut.Stage(Url, new StagedSubmissionSubmitter { Subject = subject, Permission = "submit" },
            new IndexingContext(), new SubmitOptions(null, true));
        var other = await sut.Stage(Url, Submitter(), new IndexingContext(), new SubmitOptions(null, true));

        // Assert
        same.Kind.Should().Be(StageOutcomeKind.AlreadyStaged);
        same.StagedSubmissionId.Should().Be(item.Id);
        same.Guess.Should().BeSameAs(item.Guess);
        other.Kind.Should().Be(StageOutcomeKind.StagedByOther);
        other.StagedSubmissionId.Should().Be(item.Id);
        other.Guess.Should().BeSameAs(item.Guess);
    }

    [Fact(DisplayName =
        "A BBC News page is rejected on the stage path with kind NewsReport, the same disposition the flag-off submit gives (#1813).")]
    public async Task bbc_news_rejection_carries_the_news_report_kind()
    {
        // Arrange
        var sut = Sut();

        // Act
        var outcome = await sut.Stage(
            new Uri($"https://www.bbc.co.uk/news/{_fixture.Create<Guid>()}"),
            Submitter(),
            new IndexingContext(),
            new SubmitOptions(null, true));

        // Assert
        outcome.Kind.Should().Be(StageOutcomeKind.Rejected);
        outcome.RejectionMessage.Should().Be(BbcNewsSubmitRejection.Message);
        outcome.RejectionContentKind.Should().Be(SubmitClassification.NewsReport);
    }

    [Theory(DisplayName =
        "a supervised curator's submit that would change a stored item is refused even though it has a plan, " +
        "because staging it would be discarded at approval as already existing (#2022)")]
    [InlineData(SubmitResultState.Enriched)]
    [InlineData(SubmitResultState.EpisodeAlreadyExists)]
    public async Task SupervisedEnrichWithAPlanIsRefused(SubmitResultState state)
    {
        // Arrange
        GivenPlanned(PlannedResult(_fixture.Create<string>()) with { EpisodeResult = state });
        var sut = Sut();
        var submitter = Submitter();
        submitter.Supervised = true;

        // Act
        var outcome = await sut.Stage(Url, submitter, new IndexingContext(), new SubmitOptions(null, true));

        // Assert
        outcome.Kind.Should().Be(StageOutcomeKind.Rejected);
        outcome.RejectionMessage.Should().Be(StagedSubmissionService.SupervisedNotStagedMessage);
        _mocker.GetMock<IStagedSubmissionRepository>().Verify(x => x.Save(It.IsAny<StagedSubmission>()), Times.Never);
    }

    [Fact(DisplayName =
        "a supervised curator is told that a curator must submit a link that needs one, not that it is already in " +
        "the catalogue (#2022)")]
    public async Task SupervisedLinkNeedingACuratorSaysSo()
    {
        // Arrange
        GivenPlanned(new SubmitResult(SubmitResultState.None, SubmitResultState.None, RequiresCurator: true));
        var sut = Sut();
        var submitter = Submitter();
        submitter.Supervised = true;

        // Act
        var outcome = await sut.Stage(Url, submitter, new IndexingContext(), new SubmitOptions(null, true));

        // Assert
        outcome.Kind.Should().Be(StageOutcomeKind.Rejected);
        outcome.RejectionMessage.Should().Be(StagedSubmissionService.SupervisedNeedsCuratorMessage);
    }

    [Theory(DisplayName =
        "a Spotify or Apple link of an unknown show id proposes the podcast by the platform's show name: New with that name " +
        "when none has it, Existing for one, Ambiguous for several; scraped.showName is set and the guess is unchanged (#2336)")]
    [InlineData(Service.Spotify, 0, SubmitProposedParentMode.New)]
    [InlineData(Service.Spotify, 1, SubmitProposedParentMode.Existing)]
    [InlineData(Service.Spotify, 2, SubmitProposedParentMode.Ambiguous)]
    [InlineData(Service.Apple, 0, SubmitProposedParentMode.New)]
    [InlineData(Service.Apple, 1, SubmitProposedParentMode.Existing)]
    [InlineData(Service.Apple, 2, SubmitProposedParentMode.Ambiguous)]
    public async Task PlatformShowNameProposesTheParent(Service service, int matches, SubmitProposedParentMode mode)
    {
        // Arrange
        var showName = _fixture.Create<string>();
        GivenPlanned(PlannedResult(_fixture.Create<string>()));
        var saved = new List<StagedSubmission>();
        _mocker.GetMock<IStagedSubmissionRepository>()
            .Setup(x => x.Save(It.IsAny<StagedSubmission>()))
            .Callback<StagedSubmission>(saved.Add)
            .Returns(Task.CompletedTask);
        _mocker.GetMock<IPodcastRepository>()
            .Setup(x => x.GetAllBy(It.IsAny<Expression<Func<Podcast, bool>>>()))
            .Returns(() => AsyncItems(Enumerable.Range(0, matches)
                .Select(_ => new Podcast { Id = _fixture.Create<Guid>(), Name = showName }).ToArray()));
        var sut = Sut();
        GivenCategorised(PlatformItem(service, string.Empty));
        await sut.Stage(Url, Submitter(), new IndexingContext(), new SubmitOptions(null, true));
        GivenCategorised(PlatformItem(service, showName));

        // Act
        await sut.Stage(Url, Submitter(), new IndexingContext(), new SubmitOptions(null, true));

        // Assert
        var item = saved.Last();
        item.Scraped!.ShowName.Should().Be(showName);
        item.ProposedParent!.Mode.ToString().Should().Be(mode.ToString());
        if (mode == SubmitProposedParentMode.New)
        {
            item.ProposedParent.Draft!.Name.Should().Be(showName);
        }

        item.Guess.Should().BeEquivalentTo(saved.First().Guess);
    }

    private void GivenCategorised(CategorisedItem item) =>
        _mocker.GetMock<IUrlCategoriser>()
            .Setup(x => x.Categorise(
                It.IsAny<Podcast?>(), It.IsAny<Uri>(), It.IsAny<IndexingContext>(), It.IsAny<bool>(),
                It.IsAny<NonPodcastServiceItemMetaData?>(), It.IsAny<bool>()))
            .ReturnsAsync(item);

    private CategorisedItem PlatformItem(Service service, string showName)
    {
        var showId = _fixture.Create<long>();
        var episodeId = _fixture.Create<long>();
        var link = new Uri($"https://{_fixture.Create<Guid>():N}.example/{episodeId}");
        return service == Service.Spotify
            ? new CategorisedItem(null, null, null,
                new CategorisedSpotifyItem($"{showId}", $"{episodeId}", showName, string.Empty, string.Empty,
                    _fixture.Create<string>(), string.Empty, _fixture.Create<DateTime>(), TimeSpan.FromHours(1), link,
                    false, null),
                null, null, null, service)
            : new CategorisedItem(null, null, null, null,
                new CategorisedAppleItem(showId, episodeId, showName, string.Empty, string.Empty,
                    _fixture.Create<string>(), string.Empty, _fixture.Create<DateTime>(), TimeSpan.FromHours(1), link,
                    false, null),
                null, null, service);
    }

    private void GivenPlanned(SubmitResult result) =>
        _mocker.GetMock<IUrlSubmitter>()
            .Setup(x => x.Submit(It.IsAny<Uri>(), It.IsAny<IndexingContext>(), It.IsAny<SubmitOptions>()))
            .ReturnsAsync(result);

    private SubmitResult PlannedResult(string title) => new(
        SubmitResultState.None,
        SubmitResultState.None,
        Plan: SubmitPlan.Of(new SubmitPlanSaveEpisode(_fixture.Build<Episode>().With(x => x.Title, title).Create())));

    private StagedSubmissionSubmitter Submitter() => new()
    {
        Subject = _fixture.Create<string>(),
        Permission = "curate"
    };

    private StagedSubmission StagedItem(string subject, StagedSubmissionState state) => new()
    {
        Id = _fixture.Create<Guid>(),
        State = state,
        SubmittedUrl = Url,
        NormalisedUrls = [EpisodeUrl],
        Submitter = new StagedSubmissionSubmitter { Subject = subject, Permission = "curate" },
    };

    private static async IAsyncEnumerable<T> AsyncItems<T>(params T[] items)
    {
        foreach (var item in items)
        {
            yield return item;
        }

        await Task.CompletedTask;
    }
}
