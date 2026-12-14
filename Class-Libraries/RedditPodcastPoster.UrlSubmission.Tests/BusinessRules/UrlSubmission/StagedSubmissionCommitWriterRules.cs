using AutoFixture;
using AutoFixture.Kernel;
using FluentAssertions;
using Moq;
using Moq.AutoMock;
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
using RedditPodcastPoster.UrlSubmission.Languages;
using RedditPodcastPoster.UrlSubmission.Models;
using RedditPodcastPoster.UrlSubmission.Planning;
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

    [Fact(DisplayName =
        "an extra stored URL that the submit path matches to the committed item is persisted as an enrich of that item and reported Attached (#1686)")]
    public async Task ExtraUrlThatEnrichesTheCommittedItemIsAttached()
    {
        // Arrange
        var childId = _fixture.Create<Guid>();
        var appleUrl = new Uri("https://podcasts.apple.com/gb/podcast/x/id1?i=2");
        var request = Request(ContentKind.Episode, StagedSubmissionParentKind.Podcast, _fixture.Create<Guid>(), newParent: false, childId);
        PlannedResult = EnrichResult(SubmitResultState.Enriched, childId);
        var sut = _mocker.CreateInstance<StagedSubmissionCommitWriter>();

        // Act
        var result = await sut.AttachUrl(request, appleUrl);

        // Assert
        result.Outcome.Should().Be(StagedSubmissionUrlOutcome.Attached);
        result.Url.Should().Be(appleUrl.ToString());
        _submitOptions.Select(o => o.PlanOnly).Should().Equal(true, false);
        _submitOptions.Should().OnlyContain(o => o.PodcastId == request.ParentId && o.MatchOtherServices);
    }

    [Fact(DisplayName =
        "an extra stored URL already on the committed item is reported Attached without a second write (idempotent retry) (#1686)")]
    public async Task ExtraUrlAlreadyOnTheItemIsAttachedWithoutWriting()
    {
        // Arrange
        var childId = _fixture.Create<Guid>();
        var request = Request(ContentKind.Episode, StagedSubmissionParentKind.Podcast, _fixture.Create<Guid>(), newParent: false, childId);
        PlannedResult = EnrichResult(SubmitResultState.EpisodeAlreadyExists, childId);
        var sut = _mocker.CreateInstance<StagedSubmissionCommitWriter>();

        // Act
        var result = await sut.AttachUrl(request, new Uri("https://www.youtube.com/watch?v=abc"));

        // Assert
        result.Outcome.Should().Be(StagedSubmissionUrlOutcome.Attached);
        _submitOptions.Should().ContainSingle().Which.PlanOnly.Should().BeTrue();
    }

    [Fact(DisplayName =
        "an extra stored URL that belongs to a different item is a Conflict and is never persisted (#1686)")]
    public async Task ExtraUrlOwnedByAnotherItemIsAConflict()
    {
        // Arrange
        var request = Request(ContentKind.Episode, StagedSubmissionParentKind.Podcast, _fixture.Create<Guid>(), newParent: false, _fixture.Create<Guid>());
        PlannedResult = EnrichResult(SubmitResultState.Enriched, _fixture.Create<Guid>());
        var sut = _mocker.CreateInstance<StagedSubmissionCommitWriter>();

        // Act
        var result = await sut.AttachUrl(request, new Uri("https://podcasts.apple.com/gb/podcast/x/id1?i=2"));

        // Assert
        result.Outcome.Should().Be(StagedSubmissionUrlOutcome.Conflict);
        _submitOptions.Should().ContainSingle().Which.PlanOnly.Should().BeTrue();
    }

    [Fact(DisplayName =
        "an extra stored URL that matches no stored item is NotMatched and never created as a second item (#1686)")]
    public async Task ExtraUrlThatMatchesNothingIsNotCreated()
    {
        // Arrange
        var request = Request(ContentKind.Episode, StagedSubmissionParentKind.Podcast, _fixture.Create<Guid>(), newParent: false, _fixture.Create<Guid>());
        PlannedResult = PlannedSave(new SubmitPlanSaveEpisode(_fixture.Create<Episode>()));
        var sut = _mocker.CreateInstance<StagedSubmissionCommitWriter>();

        // Act
        var result = await sut.AttachUrl(request, new Uri("https://podcasts.apple.com/gb/podcast/x/id1?i=2"));

        // Assert
        result.Outcome.Should().Be(StagedSubmissionUrlOutcome.NotMatched);
        _submitOptions.Should().ContainSingle().Which.PlanOnly.Should().BeTrue();
        _mocker.GetMock<IEpisodeRepository>().Verify(x => x.Save(It.IsAny<Episode>()), Times.Never);
    }

    [Fact(DisplayName =
        "an extra stored URL for a TV show episode or news report may only enrich the item under its existing parent (#1686)")]
    public async Task ExtraUrlUnderACatalogueParentIsEnrichOnly()
    {
        // Arrange
        var childId = _fixture.Create<Guid>();
        var showId = _fixture.Create<Guid>();
        var request = Request(ContentKind.TvShowEpisode, StagedSubmissionParentKind.TvShow, showId, newParent: false, childId);
        PlannedResult = EnrichResult(SubmitResultState.Enriched, childId);
        var sut = _mocker.CreateInstance<StagedSubmissionCommitWriter>();

        // Act
        var result = await sut.AttachUrl(request, new Uri("https://www.youtube.com/watch?v=abc"));

        // Assert
        result.Outcome.Should().Be(StagedSubmissionUrlOutcome.Attached);
        _submitOptions.Should().OnlyContain(o => o.EnrichOnly && o.Parent != null && o.Parent.Id == showId && o.PodcastId == null);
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

    private static SubmitResult EnrichResult(SubmitResultState state, Guid matchedId) =>
        new(state, SubmitResultState.None, PlayableId: matchedId);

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
