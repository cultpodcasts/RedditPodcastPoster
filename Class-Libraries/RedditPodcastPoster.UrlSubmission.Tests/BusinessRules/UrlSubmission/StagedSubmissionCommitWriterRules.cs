using System.Linq.Expressions;
using Microsoft.Extensions.Options;
using RedditPodcastPoster.Catalogue.Authority;
using RedditPodcastPoster.Models.Services;
using RedditPodcastPoster.PodcastServices.Abstractions.Categorisers;
using RedditPodcastPoster.UrlSubmission.Tests.Support;
using AutoFixture;
using AutoFixture.Kernel;
using FluentAssertions;
using Moq;
using Moq.AutoMock;
using RedditPodcastPoster.Episodes.TestSupport.Fakes;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.Models.Catalogue;
using RedditPodcastPoster.Models.ContentKinds;
using RedditPodcastPoster.Models.Cosmos;
using RedditPodcastPoster.Models.Episodes;
using RedditPodcastPoster.Models.Films;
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
using RedditPodcastPoster.UrlSubmission.Processors;
using RedditPodcastPoster.UrlSubmission.Services;
using RedditPodcastPoster.UrlSubmission.Staging;
using RedditPodcastPoster.UrlSubmission.Submitters;
using Xunit;

namespace RedditPodcastPoster.UrlSubmission.Tests.BusinessRules.UrlSubmission;

/// <summary>
/// The catalogue writes of a staged commit (#1211 / S7): R2 creates a new TV show or news organisation and never a
/// podcast; a plan writes under the pre-allocated ids; a duplicate is refused, not re-written.
/// </summary>
public class StagedSubmissionCommitWriterRules
{
    private static readonly Uri EpisodeUrl = new("https://open.spotify.com/episode/4abcXYZ?si=share");

    private readonly AutoMocker _mocker = new();
    private readonly Fixture _fixture = new();
    private readonly DomainTestFixture _domain = new();
    private readonly List<SubmitOptions> _submitOptions = [];

    public StagedSubmissionCommitWriterRules()
    {
        _fixture.Behaviors.OfType<ThrowingRecursionBehavior>().ToList().ForEach(b => _fixture.Behaviors.Remove(b));
        _fixture.Behaviors.Add(new OmitOnRecursionBehavior());
        _mocker.GetMock<IUrlSubmitter>()
            .Setup(x => x.Submit(It.IsAny<Uri>(), It.IsAny<IndexingContext>(), It.IsAny<SubmitOptions>()))
            .Callback<Uri, IndexingContext, SubmitOptions>((_, _, options) => _submitOptions.Add(options))
            .ReturnsAsync(() => PlannedResult);
        _mocker.GetMock<ICatalogueParentFromOwnerCreator>()
            .Setup(x => x.Create(It.IsAny<CreateParentFromOwnerRequest>(), It.IsAny<IndexingContext>(), It.IsAny<SubmitOptions>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => CreatorResult);
    }

    private SubmitResult PlannedResult { get; set; } = new(SubmitResultState.None, SubmitResultState.None);

    private CreateParentFromOwnerResult CreatorResult { get; set; } = new(CreateParentFromOwnerOutcome.Created);

    [Fact(DisplayName =
        "a new TV show from an owner is created under its pre-allocated id, and the episode is filed under it, never as a podcast")]
    public async Task NewTvShowParentIsCreatedWithoutAPodcast()
    {
        // Arrange
        var parentId = _fixture.Create<Guid>();
        var childId = _fixture.Create<Guid>();
        var episode = _fixture.Create<TvShowEpisode>();
        PlannedResult = PlannedSave(new SubmitPlanSavePlayable(episode));
        var sut = _mocker.CreateInstance<StagedSubmissionCommitWriter>();

        // Act
        var result = await sut.Write(Request(ContentKind.TvShowEpisode, StagedSubmissionParentKind.TvShow, parentId, newParent: true, childId));

        // Assert
        result.Outcome.Should().Be(StagedCommitWriteOutcome.Written);
        result.ParentCreated.Should().BeTrue();
        _mocker.GetMock<ICatalogueParentFromOwnerCreator>().Verify(x => x.Create(
            It.Is<CreateParentFromOwnerRequest>(r => r.Kind == CatalogueParentKind.TvShow && r.ParentId == parentId),
            It.IsAny<IndexingContext>(),
            It.IsAny<SubmitOptions>(),
            It.IsAny<CancellationToken>()), Times.Once);
        _submitOptions.Should().ContainSingle().Which.Should().Match<SubmitOptions>(o => !o.CreatePodcast && o.Parent != null && o.Parent.Id == parentId);
        _mocker.GetMock<IPodcastRepository>().Verify(x => x.Save(It.IsAny<Podcast>()), Times.Never);
        _mocker.GetMock<ITvShowEpisodeRepository>().Verify(x => x.Save(It.Is<TvShowEpisode>(e => e.Id == childId && e.TvShowId == parentId)), Times.Once);
    }

    [Fact(DisplayName = "a new news organisation from an owner is never created through a podcast submit")]
    public async Task NewNewsOrganisationNeverCreatesAPodcast()
    {
        // Arrange
        var parentId = _fixture.Create<Guid>();
        var report = _fixture.Create<NewsReport>();
        PlannedResult = PlannedSave(new SubmitPlanSavePlayable(report));
        var sut = _mocker.CreateInstance<StagedSubmissionCommitWriter>();

        // Act
        await sut.Write(Request(ContentKind.NewsReport, StagedSubmissionParentKind.NewsOrganisation, parentId, newParent: true, _fixture.Create<Guid>()));

        // Assert
        _submitOptions.Should().ContainSingle().Which.CreatePodcast.Should().BeFalse();
        _mocker.GetMock<IPodcastRepository>().Verify(x => x.Save(It.IsAny<Podcast>()), Times.Never);
    }

    [Fact(DisplayName = "a refused new TV show creates nothing: no parent, no child, and the commit may retry")]
    public async Task RefusedNewParentWritesNothing()
    {
        // Arrange
        CreatorResult = new CreateParentFromOwnerResult(CreateParentFromOwnerOutcome.NameRequired);
        var sut = _mocker.CreateInstance<StagedSubmissionCommitWriter>();

        // Act
        var result = await sut.Write(Request(ContentKind.TvShowEpisode, StagedSubmissionParentKind.TvShow, _fixture.Create<Guid>(), newParent: true, _fixture.Create<Guid>()));

        // Assert
        result.Outcome.Should().Be(StagedCommitWriteOutcome.Rejected);
        result.ParentCreated.Should().BeFalse();
        _submitOptions.Should().BeEmpty();
        _mocker.GetMock<ITvShowEpisodeRepository>().Verify(x => x.Save(It.IsAny<TvShowEpisode>()), Times.Never);
    }

    [Theory(DisplayName =
        "a new TV show or news organisation refused because its name is a live redirect source, or the redirect store is unreadable, " +
        "creates nothing and rejects with the refusal's message (parent not created, so the commit reverts and may retry) (#1792)")]
    [InlineData(CreateParentFromOwnerOutcome.RedirectConflict, CatalogueParentNameOutcome.Blocked)]
    [InlineData(CreateParentFromOwnerOutcome.RedirectCheckUnavailable, CatalogueParentNameOutcome.Unavailable)]
    public async Task RedirectRefusedNewParentWritesNothing(
        CreateParentFromOwnerOutcome outcome, CatalogueParentNameOutcome refusalOutcome)
    {
        // Arrange
        CreatorResult = new CreateParentFromOwnerResult(
            outcome, RedirectRefusal: new CatalogueNameRedirectRefusal(refusalOutcome, "name is a redirect source"));
        var sut = _mocker.CreateInstance<StagedSubmissionCommitWriter>();

        // Act
        var result = await sut.Write(Request(ContentKind.TvShowEpisode, StagedSubmissionParentKind.TvShow, _fixture.Create<Guid>(), newParent: true, _fixture.Create<Guid>()));

        // Assert
        result.Outcome.Should().Be(StagedCommitWriteOutcome.Rejected);
        result.ParentCreated.Should().BeFalse();
        result.Message.Should().Be("name is a redirect source");
        _submitOptions.Should().BeEmpty();
        _mocker.GetMock<ITvShowEpisodeRepository>().Verify(x => x.Save(It.IsAny<TvShowEpisode>()), Times.Never);
    }

    [Fact(DisplayName =
        "a new parent refused because one podcast already holds the owner rejects with that podcast's id and kind as the claimant, writing nothing (#1861)")]
    public async Task PodcastOwnsOwnerRefusalCarriesTheClaimant()
    {
        // Arrange
        var podcastId = _fixture.Create<Guid>();
        CreatorResult = new CreateParentFromOwnerResult(
            CreateParentFromOwnerOutcome.PodcastOwnsOwner, ConflictPodcastId: podcastId, ConflictPodcastIds: [podcastId]);
        var sut = _mocker.CreateInstance<StagedSubmissionCommitWriter>();

        // Act
        var result = await sut.Write(Request(ContentKind.TvShowEpisode, StagedSubmissionParentKind.TvShow, _fixture.Create<Guid>(), newParent: true, _fixture.Create<Guid>()));

        // Assert
        result.Outcome.Should().Be(StagedCommitWriteOutcome.Rejected);
        result.ParentCreated.Should().BeFalse();
        result.ClaimantId.Should().Be(podcastId);
        result.ClaimantKind.Should().Be(StagedSubmissionClaimantKind.Podcast);
        _submitOptions.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "a new parent refused because another news organisation holds the owner rejects with that parent's id and kind as the claimant (#1861)")]
    public async Task ParentOwnsOwnerRefusalCarriesTheClaimant()
    {
        // Arrange
        var holderId = _fixture.Create<Guid>();
        CreatorResult = new CreateParentFromOwnerResult(
            CreateParentFromOwnerOutcome.ParentOwnsOwner,
            ConflictParentKind: CatalogueParentKind.NewsOrganisation, ConflictParentIds: [holderId]);
        var sut = _mocker.CreateInstance<StagedSubmissionCommitWriter>();

        // Act
        var result = await sut.Write(Request(ContentKind.TvShowEpisode, StagedSubmissionParentKind.TvShow, _fixture.Create<Guid>(), newParent: true, _fixture.Create<Guid>()));

        // Assert
        result.Outcome.Should().Be(StagedCommitWriteOutcome.Rejected);
        result.ClaimantId.Should().Be(holderId);
        result.ClaimantKind.Should().Be(StagedSubmissionClaimantKind.NewsOrganisation);
    }

    [Fact(DisplayName =
        "a claimed owner held by several podcasts names no single claimant: the refusal has no claimant id, so the client does not link to a guess (#1861)")]
    public async Task AmbiguousClaimHasNoClaimant()
    {
        // Arrange
        Guid[] podcastIds = [_fixture.Create<Guid>(), _fixture.Create<Guid>()];
        CreatorResult = new CreateParentFromOwnerResult(
            CreateParentFromOwnerOutcome.PodcastOwnsOwner, ConflictPodcastIds: podcastIds);
        var sut = _mocker.CreateInstance<StagedSubmissionCommitWriter>();

        // Act
        var result = await sut.Write(Request(ContentKind.TvShowEpisode, StagedSubmissionParentKind.TvShow, _fixture.Create<Guid>(), newParent: true, _fixture.Create<Guid>()));

        // Assert
        result.Outcome.Should().Be(StagedCommitWriteOutcome.Rejected);
        result.ClaimantId.Should().BeNull();
        result.ClaimantKind.Should().BeNull();
    }

    [Fact(DisplayName = "a new podcast parent is created under its pre-allocated id with index-all-episodes off")]
    public async Task NewPodcastParentIsSavedWithIndexingOff()
    {
        // Arrange
        var parentId = _fixture.Create<Guid>();
        var childId = _fixture.Create<Guid>();
        var podcast = _fixture.Build<Podcast>().With(p => p.IndexAllEpisodes, true).Create();
        var episode = _fixture.Create<Episode>();
        PlannedResult = PlannedSave(new SubmitPlanSavePodcast(podcast), new SubmitPlanSaveEpisode(episode));
        var sut = _mocker.CreateInstance<StagedSubmissionCommitWriter>();

        // Act
        var result = await sut.Write(Request(ContentKind.Episode, StagedSubmissionParentKind.Podcast, parentId, newParent: true, childId));

        // Assert
        result.ParentCreated.Should().BeTrue();
        _submitOptions.Should().ContainSingle().Which.CreatePodcast.Should().BeTrue();
        _mocker.GetMock<IPodcastRepository>().Verify(x => x.Save(It.Is<Podcast>(p => p.Id == parentId && !p.IndexAllEpisodes)), Times.Once);
        _mocker.GetMock<IEpisodeRepository>().Verify(x => x.Save(It.Is<Episode>(e => e.Id == childId && e.PodcastId == parentId)), Times.Once);
    }

    [Fact(DisplayName = "an episode for an existing podcast is written under the podcast and the pre-allocated child id, creating no podcast")]
    public async Task ExistingPodcastEpisodeWritesUnderPreallocatedId()
    {
        // Arrange
        var podcastId = _fixture.Create<Guid>();
        var childId = _fixture.Create<Guid>();
        var episode = _fixture.Create<Episode>();
        PlannedResult = PlannedSave(new SubmitPlanSaveEpisode(episode));
        var sut = _mocker.CreateInstance<StagedSubmissionCommitWriter>();

        // Act
        var result = await sut.Write(Request(ContentKind.Episode, StagedSubmissionParentKind.Podcast, podcastId, newParent: false, childId));

        // Assert
        result.Outcome.Should().Be(StagedCommitWriteOutcome.Written);
        result.ParentCreated.Should().BeFalse();
        _submitOptions.Should().ContainSingle().Which.PodcastId.Should().Be(podcastId);
        _mocker.GetMock<IEpisodeRepository>().Verify(x => x.Save(It.Is<Episode>(e => e.Id == childId && e.PodcastId == podcastId)), Times.Once);
        _mocker.GetMock<IPodcastRepository>().Verify(x => x.Save(It.IsAny<Podcast>()), Times.Never);
    }

    [Fact(DisplayName = "a URL the catalogue already holds is reported as AlreadyExists with that item, and nothing is written")]
    public async Task EnrichedItemIsDuplicateNotANewChild()
    {
        // Arrange
        var existing = _fixture.Create<Episode>();
        PlannedResult = new SubmitResult(SubmitResultState.Enriched, SubmitResultState.None, Episode: existing);
        var sut = _mocker.CreateInstance<StagedSubmissionCommitWriter>();

        // Act
        var result = await sut.Write(Request(ContentKind.Episode, StagedSubmissionParentKind.Podcast, _fixture.Create<Guid>(), newParent: false, _fixture.Create<Guid>()));

        // Assert
        result.Outcome.Should().Be(StagedCommitWriteOutcome.AlreadyExists);
        result.ExistingId.Should().Be(existing.Id);
        _mocker.GetMock<IEpisodeRepository>().Verify(x => x.Save(It.IsAny<Episode>()), Times.Never);
    }

    [Fact(DisplayName = "a film is written under the pre-allocated id with the curator's title edit applied")]
    public async Task FilmIsWrittenWithCuratorTitle()
    {
        // Arrange
        var childId = _fixture.Create<Guid>();
        var film = _fixture.Create<Film>();
        var edited = _fixture.Create<string>();
        PlannedResult = PlannedSave(new SubmitPlanCreatePublisher(film, _fixture.Create<FileKeyKind>(), _fixture.Create<string>()));
        var sut = _mocker.CreateInstance<StagedSubmissionCommitWriter>();
        var request = Request(ContentKind.Film, parentKind: null, parentId: null, newParent: false, childId) with
        {
            Decision = new StagedSubmissionDecision { Kind = ContentKind.Film, Title = edited }
        };

        // Act
        var result = await sut.Write(request);

        // Assert
        result.Outcome.Should().Be(StagedCommitWriteOutcome.Written);
        _mocker.GetMock<IFilmRepository>().Verify(x => x.Save(It.Is<Film>(f => f.Id == childId && f.Name == edited)), Times.Once);
    }

    [Fact(DisplayName =
        "a film commit whose curator title is a name another film holds is refused and nothing is saved, even though the scraped title is free")]
    public async Task FilmRetitledToHeldNameIsRefused()
    {
        // Arrange
        var held = _fixture.Create<string>();
        var films = UseRealFilmPlanner(scrapedTitle: _fixture.Create<string>(), heldName: held);
        var sut = _mocker.CreateInstance<StagedSubmissionCommitWriter>();
        var request = FilmRequest(held.ToUpperInvariant());

        // Act
        var result = await sut.Write(request);

        // Assert
        result.Outcome.Should().Be(StagedCommitWriteOutcome.Rejected);
        result.Message.Should().Be("A film with this name already exists");
        films.Verify(x => x.Save(It.IsAny<Film>()), Times.Never);
    }

    [Fact(DisplayName =
        "a film commit whose scraped title is held by another film is written when the curator retitles it to a free name")]
    public async Task FilmRetitledFromHeldNameIsWritten()
    {
        // Arrange
        var scraped = _fixture.Create<string>();
        var free = _fixture.Create<string>();
        var films = UseRealFilmPlanner(scrapedTitle: scraped, heldName: scraped);
        var sut = _mocker.CreateInstance<StagedSubmissionCommitWriter>();
        var request = FilmRequest(free);

        // Act
        var result = await sut.Write(request);

        // Assert
        result.Outcome.Should().Be(StagedCommitWriteOutcome.Written);
        films.Verify(x => x.Save(It.Is<Film>(f => f.Id == request.ChildId && f.Name == free)), Times.Once);
    }

    private StagedCommitWriteRequest FilmRequest(string curatorTitle) =>
        Request(ContentKind.Film, parentKind: null, parentId: null, newParent: false, _fixture.Create<Guid>()) with
        {
            Decision = new StagedSubmissionDecision { Kind = ContentKind.Film, Title = curatorTitle }
        };

    /// <summary>Plans with the real film submitter, so its name rules run; one stored film holds <paramref name="heldName"/>.</summary>
    private Mock<IFilmRepository> UseRealFilmPlanner(string scrapedTitle, string heldName)
    {
        List<Film> stored = [new Film(heldName) { Id = _fixture.Create<Guid>(), Description = _fixture.Create<string>() }];
        var films = _mocker.GetMock<IFilmRepository>();
        films.Setup(x => x.GetAllBy(It.IsAny<Expression<Func<Film, bool>>>()))
            .Returns((Expression<Func<Film, bool>> predicate) => stored.Where(predicate.Compile()).ToAsyncEnumerable());

        var planner = new AutoMocker();
        planner.Use(films.Object);
        planner.Use(Options.Create(new SubmitContentTypesOptions { Enabled = true }));
        planner.Use<TimeProvider>(TimeProvider.System);
        planner.Use<INonPodcastServiceAdapterResolver>(NonPodcastSubmitAdapterResolverSupport.Create());
        planner.GetMock<ICatalogueLanguageGate>()
            .Setup(x => x.Evaluate(It.IsAny<CatalogueLanguageTexts>(), It.IsAny<bool>(), It.IsAny<SubmitOptions>()))
            .ReturnsAsync(CatalogueLanguageAdmission.Proceed());
        planner.GetMock<ICatalogueIdentityEnricher>()
            .Setup(x => x.ResolveFilmAsync(It.IsAny<string>(), It.IsAny<int?>(), It.IsAny<CatalogueIdentityChoice>(),
                It.IsAny<string?>(), It.IsAny<CancellationToken>(), It.IsAny<TimeSpan?>()))
            .ReturnsAsync(CatalogueIdentityAdmission.Proceed());
        var kindSubmitter = planner.CreateInstance<CatalogueKindSubmitter>();
        var url = new Uri($"https://tubitv.com/movies/{_fixture.Create<int>()}");
        var source = new ResolvedNonPodcastServiceItem(
            StreamingService.Tubi, Url: url, Title: scrapedTitle, Description: _fixture.Create<string>(), MadeAsFilm: true);
        var item = new CategorisedItem(null, null, null, null, null, null, source, Service.Other);
        _mocker.GetMock<IUrlSubmitter>()
            .Setup(x => x.Submit(It.IsAny<Uri>(), It.IsAny<IndexingContext>(), It.IsAny<SubmitOptions>()))
            .Returns(async (Uri _, IndexingContext _, SubmitOptions options) => (await kindSubmitter.TrySubmit(
                item,
                options with { ClassificationSignals = new SubmitClassificationSignals(url, MadeAsFilm: true) }))!);
        return films;
    }

    [Fact(DisplayName = "the curator's title and description edits are written with the episode, not left on the scrape")]
    public async Task CuratorEditsAreWrittenWithTheChild()
    {
        // Arrange
        var episode = _fixture.Create<Episode>();
        var title = _fixture.Create<string>();
        var description = _fixture.Create<string>();
        PlannedResult = PlannedSave(new SubmitPlanSaveEpisode(episode));
        var sut = _mocker.CreateInstance<StagedSubmissionCommitWriter>();
        var request = Request(ContentKind.Episode, StagedSubmissionParentKind.Podcast, _fixture.Create<Guid>(), newParent: false, _fixture.Create<Guid>()) with
        {
            Decision = new StagedSubmissionDecision
            {
                Kind = ContentKind.Episode,
                ParentKind = StagedSubmissionParentKind.Podcast,
                Title = title,
                Description = description
            }
        };

        // Act
        await sut.Write(request);

        // Assert
        _mocker.GetMock<IEpisodeRepository>().Verify(x => x.Save(It.Is<Episode>(e => e.Title == title && e.Description == description)), Times.Once);
    }

    [Fact(DisplayName = "a plan still holding a language decision is refused and nothing is written")]
    public async Task PlanWithLanguageHoldIsRefused()
    {
        // Arrange
        PlannedResult = new SubmitResult(
            SubmitResultState.None,
            SubmitResultState.None,
            LanguageHold: _fixture.Create<CatalogueLanguageHold>());
        var sut = _mocker.CreateInstance<StagedSubmissionCommitWriter>();

        // Act
        var result = await sut.Write(Request(ContentKind.Episode, StagedSubmissionParentKind.Podcast, _fixture.Create<Guid>(), newParent: false, _fixture.Create<Guid>()));

        // Assert
        result.Outcome.Should().Be(StagedCommitWriteOutcome.Rejected);
        _mocker.GetMock<IEpisodeRepository>().Verify(x => x.Save(It.IsAny<Episode>()), Times.Never);
    }

    // --- #1686: attaching the other stored URLs. Result shapes below are the real planner's (see SubmitPlanPodcastRules):
    // Enriched carries the stored item and a plan of its own save; Created carries a fresh id and a plan that creates it.

    [Fact(DisplayName =
        "an extra stored URL the plan-only submit enriches onto the committed item is persisted from that same plan (one submit, no second match) and reported Attached (#1686)")]
    public async Task ExtraUrlThatEnrichesTheCommittedItemIsAttachedFromTheDecidedPlan()
    {
        // Arrange
        var childId = _fixture.Create<Guid>();
        var appleUrl = new Uri("https://podcasts.apple.com/gb/podcast/x/id1?i=2");
        var request = Request(ContentKind.Episode, StagedSubmissionParentKind.Podcast, _fixture.Create<Guid>(), newParent: false, childId);
        PlannedResult = EnrichedEpisode(childId);
        var sut = _mocker.CreateInstance<StagedSubmissionCommitWriter>();

        // Act
        var result = await sut.AttachUrl(request, appleUrl);

        // Assert
        result.Outcome.Should().Be(StagedSubmissionUrlOutcome.Attached);
        result.Url.Should().Be(appleUrl.ToString());
        _submitOptions.Should().ContainSingle().Which.Should().Match<SubmitOptions>(
            o => o.PlanOnly && o.PodcastId == request.ParentId && o.MatchOtherServices);
        _mocker.GetMock<IEpisodeRepository>().Verify(x => x.Save(It.Is<Episode>(e => e.Id == childId)), Times.Once);
    }

    [Fact(DisplayName =
        "an extra stored URL already on the committed item is reported Attached without any write (idempotent retry) (#1686)")]
    public async Task ExtraUrlAlreadyOnTheItemIsAttachedWithoutWriting()
    {
        // Arrange
        var childId = _fixture.Create<Guid>();
        var request = Request(ContentKind.Episode, StagedSubmissionParentKind.Podcast, _fixture.Create<Guid>(), newParent: false, childId);
        var held = NewEpisode(childId);
        EpisodeServicePresence.SetYouTubeIdentity(held, "abc");
        PlannedResult = new SubmitResult(SubmitResultState.EpisodeAlreadyExists, SubmitResultState.None, Episode: held);
        var sut = _mocker.CreateInstance<StagedSubmissionCommitWriter>();

        // Act
        var result = await sut.AttachUrl(request, new Uri("https://www.youtube.com/watch?v=abc"));

        // Assert
        result.Outcome.Should().Be(StagedSubmissionUrlOutcome.Attached);
        _mocker.GetMock<IEpisodeRepository>().Verify(x => x.Save(It.IsAny<Episode>()), Times.Never);
    }

    [Theory(DisplayName =
        "an extra stored URL that matches the committed item but carries a different Spotify, Apple or YouTube id than the one the item holds for that service is a Conflict with a reason naming the service, and nothing is saved (#1828)")]
    [InlineData("https://open.spotify.com/episode/otherSpotifyId", "Spotify")]
    [InlineData("https://podcasts.apple.com/gb/podcast/x/id1?i=222", "Apple")]
    [InlineData("https://www.youtube.com/watch?v=otherVideo", "YouTube")]
    public async Task ExtraUrlWithADifferentHeldServiceIdIsAConflict(string url, string service)
    {
        // Arrange
        var childId = _fixture.Create<Guid>();
        var request = Request(ContentKind.Episode, StagedSubmissionParentKind.Podcast, _fixture.Create<Guid>(), newParent: false, childId);
        var held = NewEpisode(childId);
        EpisodeServicePresence.SetSpotifyIdentity(held, "heldSpotifyId");
        EpisodeServicePresence.SetAppleIdentity(held, 111);
        EpisodeServicePresence.SetYouTubeIdentity(held, "heldVideo");
        PlannedResult = new SubmitResult(SubmitResultState.EpisodeAlreadyExists, SubmitResultState.None, Episode: held);
        var sut = _mocker.CreateInstance<StagedSubmissionCommitWriter>();

        // Act
        var result = await sut.AttachUrl(request, new Uri(url));

        // Assert
        result.Outcome.Should().Be(StagedSubmissionUrlOutcome.Conflict);
        result.Message.Should().Be($"The URL carries a different {service} id than this item holds.");
        _mocker.GetMock<IEpisodeRepository>().Verify(x => x.Save(It.IsAny<Episode>()), Times.Never);
    }

    [Fact(DisplayName =
        "an extra stored URL that matches the committed item and carries the SAME id the item holds for that service, or a service the item holds no id for yet, is still Attached (#1828)")]
    public async Task ExtraUrlWithTheSameOrNoHeldServiceIdStaysAttached()
    {
        // Arrange
        var childId = _fixture.Create<Guid>();
        var request = Request(ContentKind.Episode, StagedSubmissionParentKind.Podcast, _fixture.Create<Guid>(), newParent: false, childId);
        var held = NewEpisode(childId);
        EpisodeServicePresence.SetSpotifyIdentity(held, "sameSpotifyId");
        EpisodeServicePresence.SetAppleIdentity(held, null);
        PlannedResult = new SubmitResult(SubmitResultState.EpisodeAlreadyExists, SubmitResultState.None, Episode: held);
        var sut = _mocker.CreateInstance<StagedSubmissionCommitWriter>();

        // Act
        var same = await sut.AttachUrl(request, new Uri("https://open.spotify.com/episode/sameSpotifyId"));
        var noAppleHeld = await sut.AttachUrl(request, new Uri("https://podcasts.apple.com/gb/podcast/x/id1?i=222"));

        // Assert
        same.Outcome.Should().Be(StagedSubmissionUrlOutcome.Attached);
        noAppleHeld.Outcome.Should().Be(StagedSubmissionUrlOutcome.Attached);
    }

    [Fact(DisplayName =
        "an extra stored URL whose enrich matches a different item is a Conflict and nothing is saved, because only the decided plan is ever persisted (#1686)")]
    public async Task ExtraUrlMatchingAnotherItemSavesNothing()
    {
        // Arrange
        var request = Request(ContentKind.Episode, StagedSubmissionParentKind.Podcast, _fixture.Create<Guid>(), newParent: false, _fixture.Create<Guid>());
        PlannedResult = EnrichedEpisode(_fixture.Create<Guid>());
        var sut = _mocker.CreateInstance<StagedSubmissionCommitWriter>();

        // Act
        var result = await sut.AttachUrl(request, new Uri("https://podcasts.apple.com/gb/podcast/x/id1?i=2"));

        // Assert
        result.Outcome.Should().Be(StagedSubmissionUrlOutcome.Conflict);
        _submitOptions.Should().ContainSingle();
        _mocker.GetMock<IEpisodeRepository>().Verify(x => x.Save(It.IsAny<Episode>()), Times.Never);
    }

    [Fact(DisplayName =
        "an extra stored URL the submit path would create as a new item is NotMatched, not a Conflict, even though the plan carries a fresh id; nothing is saved (#1686)")]
    public async Task ExtraUrlThatWouldCreateIsNotMatchedAndSavesNothing()
    {
        // Arrange
        var request = Request(ContentKind.Episode, StagedSubmissionParentKind.Podcast, _fixture.Create<Guid>(), newParent: false, _fixture.Create<Guid>());
        var created = _fixture.Create<Episode>();
        PlannedResult = new SubmitResult(SubmitResultState.Created, SubmitResultState.None,
            Episode: created, PlayableId: created.Id, Plan: SubmitPlan.Of(new SubmitPlanSaveEpisode(created)));
        var sut = _mocker.CreateInstance<StagedSubmissionCommitWriter>();

        // Act
        var result = await sut.AttachUrl(request, new Uri("https://podcasts.apple.com/gb/podcast/x/id1?i=2"));

        // Assert
        result.Outcome.Should().Be(StagedSubmissionUrlOutcome.NotMatched);
        _mocker.GetMock<IEpisodeRepository>().Verify(x => x.Save(It.IsAny<Episode>()), Times.Never);
    }

    [Fact(DisplayName =
        "an extra stored URL that matched nothing at all (no state) is NotMatched and nothing is saved (#1686)")]
    public async Task ExtraUrlWithNoMatchStateIsNotMatched()
    {
        // Arrange
        var request = Request(ContentKind.Episode, StagedSubmissionParentKind.Podcast, _fixture.Create<Guid>(), newParent: false, _fixture.Create<Guid>());
        PlannedResult = new SubmitResult(SubmitResultState.None, SubmitResultState.None, PlayableId: _fixture.Create<Guid>());
        var sut = _mocker.CreateInstance<StagedSubmissionCommitWriter>();

        // Act
        var result = await sut.AttachUrl(request, new Uri("https://podcasts.apple.com/gb/podcast/x/id1?i=2"));

        // Assert
        result.Outcome.Should().Be(StagedSubmissionUrlOutcome.NotMatched);
    }

    [Fact(DisplayName =
        "an extra stored film URL that would plan a new film under a name a film already holds is NotMatched, not Failed, and nothing is saved")]
    public async Task ExtraFilmUrlRefusedForTakenNameIsNotMatched()
    {
        // Arrange
        var request = Request(ContentKind.Episode, StagedSubmissionParentKind.Podcast, _fixture.Create<Guid>(), newParent: false, _fixture.Create<Guid>());
        PlannedResult = new SubmitResult(
            SubmitResultState.None,
            SubmitResultState.None,
            Rejected: true,
            RejectionMessage: _fixture.Create<string>(),
            FilmNameConflict: new FilmNameConflict(_fixture.Create<Guid>(), _fixture.Create<string>()));
        var sut = _mocker.CreateInstance<StagedSubmissionCommitWriter>();

        // Act
        var result = await sut.AttachUrl(request, new Uri("https://podcasts.apple.com/gb/podcast/x/id1?i=2"));

        // Assert
        result.Outcome.Should().Be(StagedSubmissionUrlOutcome.NotMatched);
    }

    [Fact(DisplayName =
        "an enrich of the committed item whose plan would also write another episode or podcast is refused as NotMatched and saves nothing (#1686)")]
    public async Task EnrichPlanWritingAnythingElseIsRefused()
    {
        // Arrange
        var childId = _fixture.Create<Guid>();
        var request = Request(ContentKind.Episode, StagedSubmissionParentKind.Podcast, _fixture.Create<Guid>(), newParent: false, childId);
        var own = NewEpisode(childId);
        PlannedResult = new SubmitResult(SubmitResultState.Enriched, SubmitResultState.None, Episode: own,
            Plan: SubmitPlan.Of(new SubmitPlanSaveEpisode(own), new SubmitPlanSaveEpisode(_fixture.Create<Episode>())));
        var sut = _mocker.CreateInstance<StagedSubmissionCommitWriter>();

        // Act
        var result = await sut.AttachUrl(request, new Uri("https://podcasts.apple.com/gb/podcast/x/id1?i=2"));

        // Assert
        result.Outcome.Should().Be(StagedSubmissionUrlOutcome.NotMatched);
        _mocker.GetMock<IEpisodeRepository>().Verify(x => x.Save(It.IsAny<Episode>()), Times.Never);
        _mocker.GetMock<IPodcastRepository>().Verify(x => x.Save(It.IsAny<Podcast>()), Times.Never);
    }

    [Fact(DisplayName =
        "an enrich of the committed item may also save the podcast it is filed under, and only that podcast (#1686)")]
    public async Task EnrichMayAlsoSaveItsOwnPodcastOnly()
    {
        // Arrange
        var childId = _fixture.Create<Guid>();
        var podcast = _fixture.Create<Podcast>();
        var request = Request(ContentKind.Episode, StagedSubmissionParentKind.Podcast, podcast.Id, newParent: false, childId);
        var own = NewEpisode(childId);
        PlannedResult = new SubmitResult(SubmitResultState.Enriched, SubmitResultState.Enriched, Episode: own,
            Plan: SubmitPlan.Of(new SubmitPlanSavePodcast(podcast), new SubmitPlanSaveEpisode(own)));
        var sut = _mocker.CreateInstance<StagedSubmissionCommitWriter>();

        // Act
        var enriched = await sut.AttachUrl(request, new Uri("https://podcasts.apple.com/gb/podcast/x/id1?i=2"));
        PlannedResult = new SubmitResult(SubmitResultState.Enriched, SubmitResultState.Enriched, Episode: own,
            Plan: SubmitPlan.Of(new SubmitPlanSavePodcast(_fixture.Create<Podcast>()), new SubmitPlanSaveEpisode(own)));
        var foreign = await sut.AttachUrl(request, new Uri("https://www.youtube.com/watch?v=abc"));

        // Assert
        enriched.Outcome.Should().Be(StagedSubmissionUrlOutcome.Attached);
        foreign.Outcome.Should().Be(StagedSubmissionUrlOutcome.NotMatched);
        _mocker.GetMock<IPodcastRepository>().Verify(x => x.Save(It.Is<Podcast>(p => p.Id == podcast.Id)), Times.Once);
        _mocker.GetMock<IPodcastRepository>().Verify(x => x.Save(It.IsAny<Podcast>()), Times.Once);
    }

    [Fact(DisplayName =
        "an extra stored URL whose submit returns a service-link conflict hold shape (unreachable: the attach uses CreateNew, #1823) matches no item and nothing is saved (#1686)")]
    public async Task ExtraUrlWithServiceLinkConflictHoldShapeIsNotMatchedAndSavesNothing()
    {
        // Arrange
        var request = Request(ContentKind.Episode, StagedSubmissionParentKind.Podcast, _fixture.Create<Guid>(), newParent: false, _fixture.Create<Guid>());
        PlannedResult = new SubmitResult(SubmitResultState.None, SubmitResultState.None,
            ServiceLinkConflict: _fixture.Create<ServiceLinkConflictHold>());
        var sut = _mocker.CreateInstance<StagedSubmissionCommitWriter>();

        // Act
        var result = await sut.AttachUrl(request, new Uri("https://podcasts.apple.com/gb/podcast/x/id1?i=2"));

        // Assert
        result.Outcome.Should().Be(StagedSubmissionUrlOutcome.NotMatched);
        _mocker.GetMock<IEpisodeRepository>().Verify(x => x.Save(It.IsAny<Episode>()), Times.Never);
    }

    [Fact(DisplayName =
        "an extra stored URL for a TV show episode is planned enrich-only under its existing parent and persists only that playable (#1686)")]
    public async Task ExtraUrlUnderATvShowIsEnrichOnlyAndSavesThePlayable()
    {
        // Arrange
        var childId = _fixture.Create<Guid>();
        var showId = _fixture.Create<Guid>();
        var request = Request(ContentKind.TvShowEpisode, StagedSubmissionParentKind.TvShow, showId, newParent: false, childId);
        var playable = _fixture.Create<TvShowEpisode>();
        playable.Id = childId;
        PlannedResult = new SubmitResult(SubmitResultState.Enriched, SubmitResultState.None,
            PlayableId: childId, Plan: SubmitPlan.Of(new SubmitPlanSavePlayable(playable)));
        var sut = _mocker.CreateInstance<StagedSubmissionCommitWriter>();

        // Act
        var result = await sut.AttachUrl(request, new Uri("https://www.youtube.com/watch?v=abc"));

        // Assert
        result.Outcome.Should().Be(StagedSubmissionUrlOutcome.Attached);
        _submitOptions.Should().ContainSingle().Which.Should().Match<SubmitOptions>(
            o => o.EnrichOnly && o.PlanOnly && o.Parent != null && o.Parent.Id == showId && o.PodcastId == null);
        _mocker.GetMock<ITvShowEpisodeRepository>().Verify(x => x.Save(It.Is<TvShowEpisode>(e => e.Id == childId)), Times.Once);
    }

    [Fact(DisplayName = "a refused or throwing extra URL is reported Failed and does not throw, so the other URLs and the commit stand (#1686)")]
    public async Task ExtraUrlFailureIsReportedNotThrown()
    {
        // Arrange
        var request = Request(ContentKind.Episode, StagedSubmissionParentKind.Podcast, _fixture.Create<Guid>(), newParent: false, _fixture.Create<Guid>());
        _mocker.GetMock<IUrlSubmitter>()
            .Setup(x => x.Submit(It.IsAny<Uri>(), It.IsAny<IndexingContext>(), It.IsAny<SubmitOptions>()))
            .ThrowsAsync(new InvalidOperationException("boom"));
        var sut = _mocker.CreateInstance<StagedSubmissionCommitWriter>();

        // Act
        var result = await sut.AttachUrl(request, new Uri("https://podcasts.apple.com/gb/podcast/x/id1?i=2"));

        // Assert
        result.Outcome.Should().Be(StagedSubmissionUrlOutcome.Failed);
        result.Message.Should().Be("boom");
    }

    [Fact(DisplayName =
        "driven by the real podcast planner's plan-only enrich result, the writer saves exactly the committed episode, with the other service's link, into the stored episode (#1686)")]
    public async Task RealPlannerEnrichResultIsPersistedIntoTheStoredEpisode()
    {
        // Arrange: the real CategorisedItemProcessor plans an enrich of a stored episode (fakes only at its edges).
        var podcast = _domain.CreatePodcast();
        var stored = _domain.CreateEpisode(e => e.PodcastId = podcast.Id);
        var enriched = _domain.CreateEpisode(e =>
        {
            e.Id = stored.Id;
            e.PodcastId = podcast.Id;
        });
        var planner = new AutoMocker();
        planner.Use<IPodcastRepository>(new InMemoryPodcastRepository());
        planner.Use<IEpisodeRepository>(new InMemoryEpisodeRepository());
        planner.GetMock<IServiceLinkConflictGate>()
            .Setup(x => x.Evaluate(It.IsAny<CategorisedItem>(), It.IsAny<SubmitOptions>()))
            .Returns(new ServiceLinkConflictOutcome(ServiceLinkConflictOutcomeKind.Proceed));
        planner.GetMock<IPodcastProcessor>()
            .Setup(x => x.AddEpisodeToExistingPodcast(It.IsAny<CategorisedItem>()))
            .ReturnsAsync(new SubmitResult(SubmitResultState.Enriched, SubmitResultState.None, Episode: enriched));
        var item = new CategorisedItem(podcast, [stored], stored, null, null, null, null, Service.Apple);
        PlannedResult = await planner.CreateInstance<CategorisedItemProcessor>().ProcessCategorisedItem(
            item, new SubmitOptions(null, MatchOtherServices: true, PlanOnly: true));
        var episodes = new InMemoryEpisodeRepository();
        _mocker.Use<IEpisodeRepository>(episodes);
        var request = Request(ContentKind.Episode, StagedSubmissionParentKind.Podcast, podcast.Id, newParent: false, stored.Id);
        var sut = _mocker.CreateInstance<StagedSubmissionCommitWriter>();

        // Act
        var result = await sut.AttachUrl(request, new Uri("https://podcasts.apple.com/gb/podcast/x/id1?i=2"));

        // Assert
        result.Outcome.Should().Be(StagedSubmissionUrlOutcome.Attached);
        episodes.SavedEpisodes.Should().ContainSingle().Which.Id.Should().Be(stored.Id);
    }

    [Fact(DisplayName = "the curator's choices are on the episode when a staged commit first saves it (#2253)")]
    public async Task ChoicesAreSavedWithTheNewEpisode()
    {
        // Arrange
        var childId = _fixture.Create<Guid>();
        var term = _fixture.Create<string>();
        var episode = _domain.CreateEpisode(x => x.SearchTerms = null);
        PlannedResult = PlannedSave(new SubmitPlanSaveEpisode(episode));
        var request = Request(ContentKind.Episode, StagedSubmissionParentKind.Podcast, _fixture.Create<Guid>(), newParent: false, childId)
            with { Choices = new StagedSubmissionChoices { KeepAsPodcast = true, SearchTerms = [term] } };
        var sut = _mocker.CreateInstance<StagedSubmissionCommitWriter>();

        // Act
        await sut.Write(request);

        // Assert
        _mocker.GetMock<IEpisodeRepository>().Verify(x => x.Save(It.Is<Episode>(e =>
            e.Id == childId && e.KeepAsPodcast && e.SearchTerms == term)), Times.Once);
    }

    private Episode NewEpisode(Guid id)
    {
        var episode = _fixture.Create<Episode>();
        episode.Id = id;
        return episode;
    }

    private SubmitResult EnrichedEpisode(Guid matchedId)
    {
        var episode = NewEpisode(matchedId);
        return new SubmitResult(SubmitResultState.Enriched, SubmitResultState.None, Episode: episode,
            Plan: SubmitPlan.Of(new SubmitPlanSaveEpisode(episode)));
    }

    private SubmitResult PlannedSave(params SubmitPlanWrite[] writes) =>
        new(SubmitResultState.Created, SubmitResultState.Created, Plan: SubmitPlan.Of(writes));

    private StagedCommitWriteRequest Request(
        ContentKind kind,
        StagedSubmissionParentKind? parentKind,
        Guid? parentId,
        bool newParent,
        Guid childId) => new(
            EpisodeUrl,
            new IndexingContext(),
            new StagedSubmissionDecision { Kind = kind, ParentKind = parentKind, ParentId = newParent ? null : parentId },
            parentId,
            newParent,
            childId,
            ChildTitle: null,
            ChildDescription: null,
            NewParentName: newParent ? _fixture.Create<string>() : null);
}
