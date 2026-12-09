using AutoFixture;
using FluentAssertions;
using Microsoft.Extensions.Options;
using Moq;
using Moq.AutoMock;
using RedditPodcastPoster.Models.ContentKinds;
using RedditPodcastPoster.Models.Podcasts;
using RedditPodcastPoster.Models.StagedSubmissions;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using RedditPodcastPoster.PodcastServices.Abstractions.Models;
using RedditPodcastPoster.UrlSubmission.Models;
using RedditPodcastPoster.UrlSubmission.Services;
using RedditPodcastPoster.UrlSubmission.Staging;
using Xunit;

namespace RedditPodcastPoster.UrlSubmission.Tests.BusinessRules.UrlSubmission;

/// <summary>The staged commit state machine: validation, ids, leases, re-check, supervised review (#1211 / S7).</summary>
public class StagedSubmissionCommitterRules
{
    private const string EpisodeLink = "https://open.spotify.com/episode/4abcXYZ?si=share";
    private const string NonPlatformLink = "https://example.com/article";

    private readonly AutoMocker _mocker = new();
    private readonly Fixture _fixture = new();
    private readonly List<Write> _writes = [];
    private readonly List<StagedCommitWriteRequest> _writeRequests = [];
    private readonly string _subject;
    private readonly string _etag;
    private readonly Podcast _podcast;
    private StagedSubmission? _document;
    private CatalogueServiceUrlOwnerStub? _owner;
    private StagedCommitWriteResult _writeResult = StagedCommitWriteResult.Written(parentCreated: false);
    private bool _etagRaceOnWrite;
    private int _writeCalls;

    public StagedSubmissionCommitterRules()
    {
        _subject = _fixture.Create<string>();
        _etag = _fixture.Create<string>();
        _podcast = _fixture.Build<Podcast>().With(p => p.Removed, false).Create();
        _mocker.Use<IOptions<SubmitStagingOptions>>(Options.Create(new SubmitStagingOptions { Enabled = true }));

        _mocker.GetMock<IStagedSubmissionRepository>()
            .Setup(x => x.GetById(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => _document);
        _mocker.GetMock<IStagedSubmissionRepository>()
            .Setup(x => x.TryReplace(It.IsAny<StagedSubmission>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Callback<StagedSubmission, string, CancellationToken>((doc, _, _) => _writes.Add(Write.Of(doc)))
            .ReturnsAsync(() => _etagRaceOnWrite ? null : _fixture.Create<string>());
        _mocker.GetMock<IPodcastRepository>()
            .Setup(x => x.GetPodcast(It.IsAny<Guid>()))
            .ReturnsAsync(() => _podcast);
        _mocker.GetMock<ICatalogueOwnershipGuard>()
            .Setup(x => x.FindOwner(It.IsAny<Uri>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => _owner?.Owner);
        _mocker.GetMock<IStagedSubmissionCommitWriter>()
            .Setup(x => x.Write(It.IsAny<StagedCommitWriteRequest>(), It.IsAny<CancellationToken>()))
            .Callback<StagedCommitWriteRequest, CancellationToken>((request, _) =>
            {
                _writeCalls++;
                _writeRequests.Add(request);
            })
            .ReturnsAsync(() => _writeResult);
    }

    [Fact(DisplayName = "submitStaging off makes every commit action a no-op: nothing is read or written")]
    public async Task FlagOffCommitsNothing()
    {
        // Arrange
        _mocker.Use<IOptions<SubmitStagingOptions>>(Options.Create(new SubmitStagingOptions { Enabled = false }));
        _document = Staged();
        var sut = _mocker.CreateInstance<StagedSubmissionCommitter>();

        // Act
        var outcome = await sut.Commit(_document.Id, null, PodcastEpisode(), _subject, new IndexingContext());

        // Assert
        outcome.Outcome.Should().Be(StagedCommitOutcomeKind.Disabled);
        _mocker.GetMock<IStagedSubmissionRepository>().Verify(x => x.GetById(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
        _writeCalls.Should().Be(0);
    }

    [Fact(DisplayName = "a commit of a missing staged item returns NotFound and writes nothing")]
    public async Task MissingItemIsNotFound()
    {
        // Arrange
        _document = null;
        var sut = _mocker.CreateInstance<StagedSubmissionCommitter>();

        // Act
        var outcome = await sut.Commit(Guid.NewGuid(), null, PodcastEpisode(), _subject, new IndexingContext());

        // Assert
        outcome.Outcome.Should().Be(StagedCommitOutcomeKind.NotFound);
        _writes.Should().BeEmpty();
    }

    [Fact(DisplayName = "a commit whose If-Match ETag no longer matches returns Conflict and writes nothing")]
    public async Task StaleEtagIsConflict()
    {
        // Arrange
        _document = Staged();
        var sut = _mocker.CreateInstance<StagedSubmissionCommitter>();

        // Act
        var outcome = await sut.Commit(_document.Id, "\"some-other-etag\"", PodcastEpisode(), _subject, new IndexingContext());

        // Assert
        outcome.Outcome.Should().Be(StagedCommitOutcomeKind.Conflict);
        _writes.Should().BeEmpty();
        _writeCalls.Should().Be(0);
    }

    [Fact(DisplayName = "a commit of a staged episode for an existing podcast pre-allocates its ids, writes once and returns Committed with those ids")]
    public async Task ExistingPodcastEpisodeCommitsWithPreallocatedIds()
    {
        // Arrange
        _document = Staged();
        var sut = _mocker.CreateInstance<StagedSubmissionCommitter>();

        // Act
        var outcome = await sut.Commit(_document.Id, _etag, PodcastEpisode(), _subject, new IndexingContext());

        // Assert
        outcome.Outcome.Should().Be(StagedCommitOutcomeKind.Committed);
        outcome.Kind.Should().Be(ContentKind.Episode);
        outcome.ParentId.Should().Be(_podcast.Id);
        outcome.ParentCreated.Should().BeFalse();
        // The allocation is written first (Committing), then the committed state; the write uses the same child id.
        _writes.Select(w => w.State).Should().ContainInOrder(StagedSubmissionState.Committing, StagedSubmissionState.Committed);
        _writeRequests.Should().ContainSingle().Which.ChildId.Should().Be(outcome.ChildId!.Value);
        _document.Commit!.ChildId.Should().Be(outcome.ChildId!.Value);
        _document.State.Should().Be(StagedSubmissionState.Committed);
    }

    [Fact(DisplayName = "a retry of a Committed item returns AlreadyCommitted with the same ids and writes nothing")]
    public async Task RetryOfCommittedItemWritesNothing()
    {
        // Arrange
        _document = Staged();
        _document.State = StagedSubmissionState.Committed;
        _document.Commit = Allocation(startedAgo: TimeSpan.FromMinutes(30), parentId: _podcast.Id);
        var sut = _mocker.CreateInstance<StagedSubmissionCommitter>();

        // Act
        var outcome = await sut.Commit(_document.Id, null, PodcastEpisode(), _subject, new IndexingContext());

        // Assert
        outcome.Outcome.Should().Be(StagedCommitOutcomeKind.AlreadyCommitted);
        outcome.ChildId.Should().Be(_document.Commit.ChildId);
        _writeCalls.Should().Be(0);
        _writes.Should().BeEmpty();
    }

    [Fact(DisplayName = "a second commit while a Committing lease is under five minutes old returns InProgress and writes nothing")]
    public async Task FreshLeaseIsInProgress()
    {
        // Arrange
        _document = Staged();
        _document.State = StagedSubmissionState.Committing;
        _document.Commit = Allocation(startedAgo: TimeSpan.FromMinutes(1), parentId: _podcast.Id);
        var sut = _mocker.CreateInstance<StagedSubmissionCommitter>();

        // Act
        var outcome = await sut.Commit(_document.Id, null, PodcastEpisode(), _subject, new IndexingContext());

        // Assert
        outcome.Outcome.Should().Be(StagedCommitOutcomeKind.InProgress);
        _writeCalls.Should().Be(0);
    }

    [Fact(DisplayName = "a Committing item older than five minutes resumes under the ids it pre-allocated, not new ones")]
    public async Task StaleLeaseResumesUnderPreallocatedIds()
    {
        // Arrange
        _document = Staged();
        _document.State = StagedSubmissionState.Committing;
        _document.Decision = PodcastEpisode();
        _document.Commit = Allocation(startedAgo: TimeSpan.FromMinutes(10), parentId: _podcast.Id);
        var preallocatedChild = _document.Commit.ChildId;
        var sut = _mocker.CreateInstance<StagedSubmissionCommitter>();

        // Act
        var outcome = await sut.Commit(_document.Id, null, null, _subject, new IndexingContext());

        // Assert
        outcome.Outcome.Should().Be(StagedCommitOutcomeKind.Committed);
        outcome.ChildId.Should().Be(preallocatedChild);
        _writeRequests.Should().ContainSingle().Which.ChildId.Should().Be(preallocatedChild);
    }

    [Fact(DisplayName = "a lost ETag race on the pre-allocation returns Conflict and writes nothing to the catalogue")]
    public async Task PreallocationEtagRaceIsConflict()
    {
        // Arrange
        _document = Staged();
        _etagRaceOnWrite = true;
        var sut = _mocker.CreateInstance<StagedSubmissionCommitter>();

        // Act
        var outcome = await sut.Commit(_document.Id, _etag, PodcastEpisode(), _subject, new IndexingContext());

        // Assert
        outcome.Outcome.Should().Be(StagedCommitOutcomeKind.Conflict);
        _writeCalls.Should().Be(0);
    }

    [Fact(DisplayName = "when the catalogue already holds the URL at re-check, the item is discarded as AlreadyExists with a link to that item")]
    public async Task RecheckFindingTheUrlDiscardsWithLink()
    {
        // Arrange
        _document = Staged();
        var existing = _fixture.Create<Guid>();
        _owner = new CatalogueServiceUrlOwnerStub(new CatalogueServiceUrlOwner(
            ContentKind.TvShowEpisode.ToString(), _fixture.Create<string>(), PlayableId: existing, ParentId: _fixture.Create<Guid>()));
        var sut = _mocker.CreateInstance<StagedSubmissionCommitter>();

        // Act
        var outcome = await sut.Commit(_document.Id, null, PodcastEpisode(), _subject, new IndexingContext());

        // Assert
        outcome.Outcome.Should().Be(StagedCommitOutcomeKind.AlreadyExists);
        outcome.ChildId.Should().Be(existing);
        _document.State.Should().Be(StagedSubmissionState.Discarded);
        _document.Commit!.Error.Should().Be(StagedSubmissionCommitter.AlreadyExistsCode);
        _writeCalls.Should().Be(0);
    }

    [Fact(DisplayName = "a resumed commit whose child the catalogue already holds under its own pre-allocated id completes instead of discarding")]
    public async Task ResumeAfterOwnWriteCompletes()
    {
        // Arrange
        _document = Staged();
        _document.State = StagedSubmissionState.Committing;
        _document.Decision = PodcastEpisode();
        _document.Commit = Allocation(startedAgo: TimeSpan.FromMinutes(10), parentId: _podcast.Id);
        _owner = new CatalogueServiceUrlOwnerStub(new CatalogueServiceUrlOwner(
            ContentKind.NewsReport.ToString(), _fixture.Create<string>(), PlayableId: _document.Commit.ChildId));
        var sut = _mocker.CreateInstance<StagedSubmissionCommitter>();

        // Act
        var outcome = await sut.Commit(_document.Id, null, null, _subject, new IndexingContext());

        // Assert
        outcome.Outcome.Should().Be(StagedCommitOutcomeKind.Committed);
        _writeCalls.Should().Be(1);
    }

    [Fact(DisplayName = "a writer refusal before any write returns the item to Staged with its ids cleared, so a corrected decision can commit")]
    public async Task RefusalBeforeWriteReturnsToStaged()
    {
        // Arrange
        _document = Staged();
        _writeResult = StagedCommitWriteResult.Rejected("A language decision is still required.");
        var sut = _mocker.CreateInstance<StagedSubmissionCommitter>();

        // Act
        var outcome = await sut.Commit(_document.Id, null, PodcastEpisode(), _subject, new IndexingContext());

        // Assert
        outcome.Outcome.Should().Be(StagedCommitOutcomeKind.Rejected);
        outcome.Message.Should().Contain("language");
        _document.State.Should().Be(StagedSubmissionState.Staged);
        _document.Commit.Should().BeNull();
    }

    [Fact(DisplayName = "a refusal after a new parent was written keeps the Committing lease so a retry resumes under the same parent id")]
    public async Task RefusalAfterParentWriteKeepsLease()
    {
        // Arrange
        _document = Staged();
        _writeResult = StagedCommitWriteResult.Rejected("The child could not be filed.", parentCreated: true);
        var sut = _mocker.CreateInstance<StagedSubmissionCommitter>();

        // Act
        var outcome = await sut.Commit(_document.Id, null, PodcastEpisode(), _subject, new IndexingContext());

        // Assert
        outcome.Outcome.Should().Be(StagedCommitOutcomeKind.Rejected);
        _document.State.Should().Be(StagedSubmissionState.Committing);
        _document.Commit.Should().NotBeNull();
    }

    [Fact(DisplayName = "a writer that finds the child already held discards the item as AlreadyExists and links the held item")]
    public async Task WriterFindingDuplicateDiscardsWithLink()
    {
        // Arrange
        _document = Staged();
        var held = _fixture.Create<Guid>();
        _writeResult = StagedCommitWriteResult.Exists(held);
        var sut = _mocker.CreateInstance<StagedSubmissionCommitter>();

        // Act
        var outcome = await sut.Commit(_document.Id, null, PodcastEpisode(), _subject, new IndexingContext());

        // Assert
        outcome.Outcome.Should().Be(StagedCommitOutcomeKind.AlreadyExists);
        outcome.ChildId.Should().Be(held);
        _document.State.Should().Be(StagedSubmissionState.Discarded);
    }

    [Fact(DisplayName = "a TV episode cannot be committed for a URL that files under no parent, and nothing is written")]
    public async Task TvEpisodeNeedsPlatformLink()
    {
        // Arrange
        _document = Staged(new Uri(NonPlatformLink));
        var show = _fixture.Create<Guid>();
        var sut = _mocker.CreateInstance<StagedSubmissionCommitter>();

        // Act
        var outcome = await sut.Commit(_document.Id, null, TvEpisode(show), _subject, new IndexingContext());

        // Assert
        outcome.Outcome.Should().Be(StagedCommitOutcomeKind.InvalidDecision);
        _writes.Should().BeEmpty();
    }

    [Theory(DisplayName = "a decision whose parent kind does not fit its kind is refused before any write")]
    [InlineData(ContentKind.Episode, StagedSubmissionParentKind.TvShow)]
    [InlineData(ContentKind.TvShowEpisode, StagedSubmissionParentKind.Podcast)]
    [InlineData(ContentKind.NewsReport, StagedSubmissionParentKind.TvShow)]
    public async Task MismatchedParentKindIsRefused(ContentKind kind, StagedSubmissionParentKind parentKind)
    {
        // Arrange
        _document = Staged();
        var decision = new StagedSubmissionDecision { Kind = kind, ParentKind = parentKind, ParentId = _fixture.Create<Guid>() };
        var sut = _mocker.CreateInstance<StagedSubmissionCommitter>();

        // Act
        var outcome = await sut.Commit(_document.Id, null, decision, _subject, new IndexingContext());

        // Assert
        outcome.Outcome.Should().Be(StagedCommitOutcomeKind.InvalidDecision);
        _writes.Should().BeEmpty();
    }

    [Fact(DisplayName = "a film with a parent is refused, because a film has no parent")]
    public async Task FilmWithParentIsRefused()
    {
        // Arrange
        _document = Staged();
        var decision = new StagedSubmissionDecision { Kind = ContentKind.Film, ParentKind = StagedSubmissionParentKind.TvShow, ParentId = _fixture.Create<Guid>() };
        var sut = _mocker.CreateInstance<StagedSubmissionCommitter>();

        // Act
        var outcome = await sut.Commit(_document.Id, null, decision, _subject, new IndexingContext());

        // Assert
        outcome.Outcome.Should().Be(StagedCommitOutcomeKind.InvalidDecision);
        _writes.Should().BeEmpty();
    }

    [Fact(DisplayName = "a news show is never created by a commit, so a new news show parent is refused")]
    public async Task NewNewsShowIsRefused()
    {
        // Arrange
        _document = Staged(new Uri(EpisodeLink));
        var decision = new StagedSubmissionDecision { Kind = ContentKind.NewsReport, ParentKind = StagedSubmissionParentKind.NewsShow, NewParentName = _fixture.Create<string>() };
        var sut = _mocker.CreateInstance<StagedSubmissionCommitter>();

        // Act
        var outcome = await sut.Commit(_document.Id, null, decision, _subject, new IndexingContext());

        // Assert
        outcome.Outcome.Should().Be(StagedCommitOutcomeKind.InvalidDecision);
        _writes.Should().BeEmpty();
    }

    [Fact(DisplayName = "an existing parent that the catalogue does not hold is refused as ParentNotFound")]
    public async Task MissingExistingParentIsNotFound()
    {
        // Arrange
        _document = Staged();
        _mocker.GetMock<IPodcastRepository>()
            .Setup(x => x.GetPodcast(It.IsAny<Guid>()))
            .ReturnsAsync((Podcast?)null);
        var sut = _mocker.CreateInstance<StagedSubmissionCommitter>();

        // Act
        var outcome = await sut.Commit(_document.Id, null, PodcastEpisode(), _subject, new IndexingContext());

        // Assert
        outcome.Outcome.Should().Be(StagedCommitOutcomeKind.ParentNotFound);
        _writes.Should().BeEmpty();
    }

    [Fact(DisplayName = "a removed podcast parent is refused as ParentRemoved, so nothing is filed under a removed podcast")]
    public async Task RemovedPodcastParentIsRefused()
    {
        // Arrange
        _document = Staged();
        var removed = _fixture.Build<Podcast>().With(p => p.Removed, true).Create();
        _mocker.GetMock<IPodcastRepository>()
            .Setup(x => x.GetPodcast(It.IsAny<Guid>()))
            .ReturnsAsync(removed);
        var sut = _mocker.CreateInstance<StagedSubmissionCommitter>();

        // Act
        var outcome = await sut.Commit(_document.Id, null, PodcastEpisode(), _subject, new IndexingContext());

        // Assert
        outcome.Outcome.Should().Be(StagedCommitOutcomeKind.ParentRemoved);
        _writes.Should().BeEmpty();
    }

    [Fact(DisplayName = "a scrape with a language hold needs an answer, and cancelling the hold writes nothing")]
    public async Task LanguageHoldNeedsAnswer()
    {
        // Arrange
        _document = Staged();
        _document.Scraped.Language = new StagedSubmissionLanguage
        {
            Detected = "fr",
            Hold = new StagedSubmissionLanguageHold { Code = "fr", Name = "French" }
        };
        var sut = _mocker.CreateInstance<StagedSubmissionCommitter>();

        // Act
        var unanswered = await sut.Commit(_document.Id, null, PodcastEpisode(), _subject, new IndexingContext());
        var decision = PodcastEpisode();
        decision.Language = "cancel";
        var cancelled = await sut.Commit(_document.Id, null, decision, _subject, new IndexingContext());

        // Assert
        unanswered.Outcome.Should().Be(StagedCommitOutcomeKind.DecisionRequired);
        cancelled.Outcome.Should().Be(StagedCommitOutcomeKind.Cancelled);
        _writes.Should().BeEmpty();
    }

    [Fact(DisplayName = "an identity selection must name one of the scraped candidates, otherwise it is refused")]
    public async Task IdentitySelectionMustBeACandidate()
    {
        // Arrange
        _document = Staged();
        _document.Scraped.Identity = new StagedSubmissionIdentity
        {
            Candidates =
            [
                new StagedSubmissionIdentityCandidate { Key = "candidate-a", Title = "A", Kind = "tvShow", Source = "tvdb" }
            ]
        };
        var decision = PodcastEpisode();
        decision.Identity = "select";
        decision.SelectedIdentityKey = "not-a-candidate";
        var sut = _mocker.CreateInstance<StagedSubmissionCommitter>();

        // Act
        var outcome = await sut.Commit(_document.Id, null, decision, _subject, new IndexingContext());

        // Assert
        outcome.Outcome.Should().Be(StagedCommitOutcomeKind.InvalidDecision);
        _writes.Should().BeEmpty();
    }

    [Fact(DisplayName = "a commit with no decision and none stored returns DecisionRequired and writes nothing")]
    public async Task NoDecisionIsRefused()
    {
        // Arrange
        _document = Staged();
        var sut = _mocker.CreateInstance<StagedSubmissionCommitter>();

        // Act
        var outcome = await sut.Commit(_document.Id, null, null, _subject, new IndexingContext());

        // Assert
        outcome.Outcome.Should().Be(StagedCommitOutcomeKind.DecisionRequired);
        _writes.Should().BeEmpty();
    }

    [Fact(DisplayName = "a supervised curator's Add stores the chosen kind, parent and edits and moves the item to AwaitingSupervisorReview without writing")]
    public async Task SupervisedAddStoresDecisionForReview()
    {
        // Arrange
        _document = Staged(supervised: true);
        var supervisors = new[] { _fixture.Create<string>() };
        var sut = _mocker.CreateInstance<StagedSubmissionCommitter>();
        var decision = PodcastEpisode();
        decision.Title = _fixture.Create<string>();

        // Act
        var outcome = await sut.SubmitForSupervisorReview(_document.Id, _etag, _document.Submitter.Subject, decision, supervisors);

        // Assert
        outcome.Outcome.Should().Be(StagedCommitOutcomeKind.AwaitingSupervisorReview);
        _document.State.Should().Be(StagedSubmissionState.AwaitingSupervisorReview);
        _document.Decision.Should().BeSameAs(decision);
        _document.Submitter.SupervisorSubjects.Should().BeEquivalentTo(supervisors);
        _writes.Should().ContainSingle().Which.State.Should().Be(StagedSubmissionState.AwaitingSupervisorReview);
        _writeCalls.Should().Be(0);
    }

    [Fact(DisplayName = "only the supervised curator who staged the item may send it for review")]
    public async Task OnlyTheSupervisedSubmitterMayAdd()
    {
        // Arrange
        _document = Staged(supervised: false);
        var sut = _mocker.CreateInstance<StagedSubmissionCommitter>();

        // Act
        var outcome = await sut.SubmitForSupervisorReview(_document.Id, null, _document.Submitter.Subject, PodcastEpisode(), null);

        // Assert
        outcome.Outcome.Should().Be(StagedCommitOutcomeKind.NotPermitted);
        _document.State.Should().Be(StagedSubmissionState.Staged);
    }

    [Fact(DisplayName = "a supervisor outside the captured supervisor list may not approve, and nothing is committed")]
    public async Task SupervisorOutsideListCannotApprove()
    {
        // Arrange
        _document = AwaitingReview(supervisors: [_fixture.Create<string>()]);
        var sut = _mocker.CreateInstance<StagedSubmissionCommitter>();

        // Act
        var outcome = await sut.ApproveSupervisorReview(_document.Id, null, _fixture.Create<string>(), new IndexingContext());

        // Assert
        outcome.Outcome.Should().Be(StagedCommitOutcomeKind.NotPermitted);
        _writeCalls.Should().Be(0);
    }

    [Fact(DisplayName = "an approved item runs the normal commit with the decision the supervised curator stored")]
    public async Task ApprovalRunsNormalCommit()
    {
        // Arrange
        var supervisor = _fixture.Create<string>();
        _document = AwaitingReview(supervisors: [supervisor]);
        var sut = _mocker.CreateInstance<StagedSubmissionCommitter>();

        // Act
        var outcome = await sut.ApproveSupervisorReview(_document.Id, null, supervisor, new IndexingContext());

        // Assert
        outcome.Outcome.Should().Be(StagedCommitOutcomeKind.Committed);
        outcome.ParentId.Should().Be(_podcast.Id);
        _writeCalls.Should().Be(1);
    }

    [Fact(DisplayName = "a supervisor may send an item back to Staged, which clears the stored decision and writes nothing")]
    public async Task ReturnClearsDecision()
    {
        // Arrange
        var supervisor = _fixture.Create<string>();
        _document = AwaitingReview(supervisors: [supervisor]);
        var sut = _mocker.CreateInstance<StagedSubmissionCommitter>();

        // Act
        var outcome = await sut.ReturnSupervisorReview(_document.Id, null, supervisor, "Wrong parent");

        // Assert
        outcome.Outcome.Should().Be(StagedCommitOutcomeKind.Returned);
        _document.State.Should().Be(StagedSubmissionState.Staged);
        _document.Decision.Should().BeNull();
        _writeCalls.Should().Be(0);
    }

    [Fact(DisplayName = "returning an item needs a reason")]
    public async Task ReturnNeedsReason()
    {
        // Arrange
        _document = AwaitingReview(supervisors: []);
        var sut = _mocker.CreateInstance<StagedSubmissionCommitter>();

        // Act
        var outcome = await sut.ReturnSupervisorReview(_document.Id, null, _fixture.Create<string>(), "  ");

        // Assert
        outcome.Outcome.Should().Be(StagedCommitOutcomeKind.ReasonRequired);
        _document.State.Should().Be(StagedSubmissionState.AwaitingSupervisorReview);
    }

    [Fact(DisplayName = "an approval of an item that is not awaiting review is NotStaged, so a staged item cannot skip the supervisor")]
    public async Task ApprovalNeedsAwaitingReview()
    {
        // Arrange
        _document = Staged();
        var sut = _mocker.CreateInstance<StagedSubmissionCommitter>();

        // Act
        var outcome = await sut.ApproveSupervisorReview(_document.Id, null, _fixture.Create<string>(), new IndexingContext());

        // Assert
        outcome.Outcome.Should().Be(StagedCommitOutcomeKind.NotStaged);
        _writeCalls.Should().Be(0);
    }

    private StagedSubmission Staged(Uri? url = null, bool supervised = false) => _fixture
        .Build<StagedSubmission>()
        .With(x => x.SubmittedUrl, url ?? new Uri(EpisodeLink))
        .With(x => x.State, StagedSubmissionState.Staged)
        .With(x => x.Submitter, new StagedSubmissionSubmitter
        {
            Subject = _subject,
            Permission = supervised ? "curate:supervised" : "curate",
            Supervised = supervised
        })
        .With(x => x.Scraped, new StagedSubmissionScrapedItem { Title = _fixture.Create<string>(), Description = _fixture.Create<string>() })
        .With(x => x.Decision, (StagedSubmissionDecision?)null)
        .With(x => x.Commit, (StagedSubmissionCommit?)null)
        .With(x => x.ProposedParent, (StagedSubmissionParent?)null)
        .With(x => x.ETag, _etag)
        .Create();

    private StagedSubmission AwaitingReview(string[] supervisors)
    {
        var doc = Staged(supervised: true);
        doc.State = StagedSubmissionState.AwaitingSupervisorReview;
        doc.Decision = PodcastEpisode();
        doc.Submitter.SupervisorSubjects = supervisors.Length == 0 ? null : supervisors;
        return doc;
    }

    private StagedSubmissionDecision PodcastEpisode() => new()
    {
        Kind = ContentKind.Episode,
        ParentKind = StagedSubmissionParentKind.Podcast,
        ParentId = _podcast.Id
    };

    private StagedSubmissionDecision TvEpisode(Guid showId) => new()
    {
        Kind = ContentKind.TvShowEpisode,
        ParentKind = StagedSubmissionParentKind.TvShow,
        ParentId = showId
    };

    private StagedSubmissionCommit Allocation(TimeSpan startedAgo, Guid parentId) => new()
    {
        Kind = ContentKind.Episode,
        ParentKind = StagedSubmissionParentKind.Podcast,
        ParentId = parentId,
        ChildId = _fixture.Create<Guid>(),
        StartedAt = DateTime.UtcNow - startedAgo,
        Steps = ["allocated"]
    };

    /// <summary>Snapshot of one document write: the state and ids as they were at the write.</summary>
    private sealed record Write(StagedSubmissionState State, Guid? ChildId)
    {
        public static Write Of(StagedSubmission doc) => new(doc.State, doc.Commit?.ChildId);
    }

    /// <summary>Owner returned by the ownership guard; null Owner means the URL is unowned.</summary>
    private sealed record CatalogueServiceUrlOwnerStub(CatalogueServiceUrlOwner? Owner);
}
