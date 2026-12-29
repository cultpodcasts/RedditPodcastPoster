using AutoFixture;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Moq;
using Moq.AutoMock;
using RedditPodcastPoster.Models.Catalogue;
using RedditPodcastPoster.Models.ContentKinds;
using RedditPodcastPoster.Models.News;
using RedditPodcastPoster.Models.Podcasts;
using RedditPodcastPoster.Models.StagedSubmissions;
using RedditPodcastPoster.Models.TvShows;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using RedditPodcastPoster.PodcastServices.Abstractions.Models;
using RedditPodcastPoster.UrlSubmission.Categorisation;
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
    private int _failWriteNumber;
    private bool _renewedBeforeAttach;
    private int _writeCalls;
    private readonly List<Uri> _attachedUrls = [];
    private readonly Dictionary<Uri, StagedSubmissionUrlOutcome> _attachResults = [];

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
            .ReturnsAsync(() => _etagRaceOnWrite || _writes.Count == _failWriteNumber ? null : _fixture.Create<string>());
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
        _mocker.GetMock<IStagedSubmissionCommitWriter>()
            .Setup(x => x.AttachUrl(It.IsAny<StagedCommitWriteRequest>(), It.IsAny<Uri>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((StagedCommitWriteRequest _, Uri url, CancellationToken _) =>
            {
                _renewedBeforeAttach = _writes.Count == 2 && _writes.All(w => w.State == StagedSubmissionState.Committing);
                var outcome = _attachResults.GetValueOrDefault(url, StagedSubmissionUrlOutcome.Attached);
                if (outcome == StagedSubmissionUrlOutcome.Attached)
                {
                    _attachedUrls.Add(url);
                }

                return new StagedSubmissionCommitUrl { Url = url.ToString(), Outcome = outcome };
            });
    }

    [Fact(DisplayName =
        "with submitStaging off a pending staged item is still committed and attaches every stored URL, with the same per-URL outcomes as with the flag on (#1844)")]
    public async Task FlagOffStillCommitsAndAttachesEveryStoredUrl()
    {
        // Arrange
        _mocker.Use<IOptions<SubmitStagingOptions>>(Options.Create(new SubmitStagingOptions { Enabled = false }));
        _document = Staged(storedUrls: [SpotifyUrl, AppleUrl, YouTubeUrl]);
        var sut = _mocker.CreateInstance<StagedSubmissionCommitter>();

        // Act
        var outcome = await sut.Commit(_document.Id, _etag, PodcastEpisode(), _subject, new IndexingContext());

        // Assert
        outcome.Outcome.Should().Be(StagedCommitOutcomeKind.Committed);
        _attachedUrls.Should().Equal(new Uri(AppleUrl), new Uri(YouTubeUrl));
        outcome.Urls.Should().HaveCount(2).And.OnlyContain(u => u.Outcome == StagedSubmissionUrlOutcome.Attached);
        _document.State.Should().Be(StagedSubmissionState.Committed);
        _document.Commit!.Urls.Should().BeEquivalentTo(outcome.Urls);
    }

    [Fact(DisplayName =
        "with submitStaging off a supervised curator's Add is rejected as Disabled and nothing is saved or changed, so no AwaitingSupervisorReview item that nobody can read, approve or return is created (#1849)")]
    public async Task FlagOffRejectsSupervisedAdd()
    {
        // Arrange
        _mocker.Use<IOptions<SubmitStagingOptions>>(Options.Create(new SubmitStagingOptions { Enabled = false }));
        _document = Staged(supervised: true);
        var sut = _mocker.CreateInstance<StagedSubmissionCommitter>();

        // Act
        var outcome = await sut.SubmitForSupervisorReview(_document.Id, _etag, _subject, PodcastEpisode(), null);

        // Assert
        outcome.Outcome.Should().Be(StagedCommitOutcomeKind.Disabled);
        outcome.Message.Should().NotBeNullOrWhiteSpace();
        _document.State.Should().Be(StagedSubmissionState.Staged);
        _document.Decision.Should().BeNull();
        _writes.Should().BeEmpty();
        _writeCalls.Should().Be(0);
    }

    [Fact(DisplayName =
        "with submitStaging off the supervisor approve and return stay behind the flag: they are not part of the #1844 commit/discard change")]
    public async Task FlagOffKeepsSupervisorApproveAndReturnDisabled()
    {
        // Arrange
        _mocker.Use<IOptions<SubmitStagingOptions>>(Options.Create(new SubmitStagingOptions { Enabled = false }));
        _document = Staged(supervised: true);
        var sut = _mocker.CreateInstance<StagedSubmissionCommitter>();

        // Act
        var approve = await sut.ApproveSupervisorReview(_document.Id, _etag, _subject, false, new IndexingContext());
        var returned = await sut.ReturnSupervisorReview(_document.Id, _etag, _subject, false, "reason");

        // Assert
        approve.Outcome.Should().Be(StagedCommitOutcomeKind.Disabled);
        returned.Outcome.Should().Be(StagedCommitOutcomeKind.Disabled);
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

    [Fact(DisplayName = "a resumed commit whose child the writer finds under its own pre-allocated id completes as Committed, not AlreadyExists")]
    public async Task ResumeAfterOwnWriteCompletes()
    {
        // Arrange
        _document = Staged();
        _document.State = StagedSubmissionState.Committing;
        _document.Decision = PodcastEpisode();
        _document.Commit = Allocation(startedAgo: TimeSpan.FromMinutes(10), parentId: _podcast.Id);
        var ownChild = _document.Commit.ChildId;
        _owner = new CatalogueServiceUrlOwnerStub(new CatalogueServiceUrlOwner(
            ContentKind.Episode.ToString(), _fixture.Create<string>(), PlayableId: ownChild));
        // The real writer result for a crash after its own write: the PlanOnly re-submit reports the stored child.
        _writeResult = StagedCommitWriteResult.Exists(ownChild);
        var sut = _mocker.CreateInstance<StagedSubmissionCommitter>();

        // Act
        var outcome = await sut.Commit(_document.Id, null, null, _subject, new IndexingContext());

        // Assert
        outcome.Outcome.Should().Be(StagedCommitOutcomeKind.Committed);
        outcome.ChildId.Should().Be(ownChild);
        _writeCalls.Should().Be(1);
        _document.State.Should().Be(StagedSubmissionState.Committed);
    }

    [Fact(DisplayName = "a resume whose writer finds a different held child discards it as AlreadyExists, because another item holds the URL")]
    public async Task ResumeWithForeignHeldChildDiscards()
    {
        // Arrange
        _document = Staged();
        _document.State = StagedSubmissionState.Committing;
        _document.Decision = PodcastEpisode();
        _document.Commit = Allocation(startedAgo: TimeSpan.FromMinutes(10), parentId: _podcast.Id);
        var foreign = _fixture.Create<Guid>();
        _writeResult = StagedCommitWriteResult.Exists(foreign);
        var sut = _mocker.CreateInstance<StagedSubmissionCommitter>();

        // Act
        var outcome = await sut.Commit(_document.Id, null, null, _subject, new IndexingContext());

        // Assert
        outcome.Outcome.Should().Be(StagedCommitOutcomeKind.AlreadyExists);
        outcome.ChildId.Should().Be(foreign);
        _document.State.Should().Be(StagedSubmissionState.Discarded);
    }

    [Fact(DisplayName = "a resume claims the expired lease first, refreshing its StartedAt, before the catalogue write")]
    public async Task ResumeClaimsLeaseBeforeWriting()
    {
        // Arrange
        _document = Staged();
        _document.State = StagedSubmissionState.Committing;
        _document.Decision = PodcastEpisode();
        _document.Commit = Allocation(startedAgo: TimeSpan.FromMinutes(10), parentId: _podcast.Id);
        var staleStart = _document.Commit.StartedAt;
        var sut = _mocker.CreateInstance<StagedSubmissionCommitter>();

        // Act
        var outcome = await sut.Commit(_document.Id, null, null, _subject, new IndexingContext());

        // Assert
        outcome.Outcome.Should().Be(StagedCommitOutcomeKind.Committed);
        _document.Commit!.StartedAt.Should().BeAfter(staleStart);
        _writes.Select(w => w.State).Should().ContainInOrder(StagedSubmissionState.Committing, StagedSubmissionState.Committed);
        _writeCalls.Should().Be(1);
    }

    [Fact(DisplayName = "a resume that loses the ETag race on its lease claim returns Conflict and writes nothing to the catalogue")]
    public async Task ResumeLeaseClaimRaceIsConflict()
    {
        // Arrange
        _document = Staged();
        _document.State = StagedSubmissionState.Committing;
        _document.Decision = PodcastEpisode();
        _document.Commit = Allocation(startedAgo: TimeSpan.FromMinutes(10), parentId: _podcast.Id);
        _etagRaceOnWrite = true;
        var sut = _mocker.CreateInstance<StagedSubmissionCommitter>();

        // Act
        var outcome = await sut.Commit(_document.Id, null, null, _subject, new IndexingContext());

        // Assert
        outcome.Outcome.Should().Be(StagedCommitOutcomeKind.Conflict);
        _writeCalls.Should().Be(0);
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

    [Fact(DisplayName =
        "a staged commit refused for a 📱 mobile-version title (#1892) is Rejected with the refusal message, returns the item to Staged with its ids and decision cleared, and writes nothing else; the API answers a Rejected outcome 422")]
    public async Task MobileVersionRefusalReturnsToStaged()
    {
        // Arrange
        _document = Staged();
        var refusal = MobileVersionSubmitRefusal.Refuse(new CategorisedItem(
            null, [], null, null, null,
            new CategorisedYouTubeItem("c", "F9BDbjGjY9o", "Show", "d", "p", "Episode \U0001F4F1", "d",
                DateTime.UtcNow.AddDays(-1), TimeSpan.FromMinutes(5), null, false, null, null),
            null, Service.YouTube));
        _writeResult = StagedCommitWriteResult.Rejected(refusal.RejectionMessage);
        var sut = _mocker.CreateInstance<StagedSubmissionCommitter>();

        // Act
        var outcome = await sut.Commit(_document.Id, null, PodcastEpisode(), _subject, new IndexingContext());

        // Assert
        outcome.Outcome.Should().Be(StagedCommitOutcomeKind.Rejected);
        outcome.Message.Should().Be(refusal.RejectionMessage).And.Contain("\U0001F4F1");
        _document.State.Should().Be(StagedSubmissionState.Staged);
        _document.Commit.Should().BeNull();
        _document.Decision.Should().BeNull();
    }

    [Fact(DisplayName = "a claimed-owner refusal passes the claimant id and kind through the committer's Rejected outcome (#1861)")]
    public async Task ClaimedOwnerRefusalCarriesTheClaimant()
    {
        // Arrange
        var claimant = Guid.NewGuid();
        _document = Staged();
        _writeResult = StagedCommitWriteResult.RejectedClaimedOwner(
            "The new TvShow could not be created: PodcastOwnsOwner.", claimant, StagedSubmissionClaimantKind.Podcast);
        var sut = _mocker.CreateInstance<StagedSubmissionCommitter>();

        // Act
        var outcome = await sut.Commit(_document.Id, null, PodcastEpisode(), _subject, new IndexingContext());

        // Assert
        outcome.Outcome.Should().Be(StagedCommitOutcomeKind.Rejected);
        outcome.ClaimantId.Should().Be(claimant);
        outcome.ClaimantKind.Should().Be(StagedSubmissionClaimantKind.Podcast);
        _document.State.Should().Be(StagedSubmissionState.Staged);
    }

    [Fact(DisplayName = "a refusal after a new parent was written keeps the Committing lease so a retry resumes under the same parent id, and the outcome reports that parent id as created")]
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
        outcome.ParentCreated.Should().BeTrue();
        outcome.ParentId.Should().Be(_document.Commit!.ParentId);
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

    [Fact(DisplayName = "a supervised curator may not send someone else's staged item to review, and nothing changes")]
    public async Task OnlyTheSubmitterMayAdd()
    {
        // Arrange
        _document = Staged(supervised: true);
        var sut = _mocker.CreateInstance<StagedSubmissionCommitter>();

        // Act
        var outcome = await sut.SubmitForSupervisorReview(_document.Id, null, _fixture.Create<string>(), PodcastEpisode(), null);

        // Assert
        outcome.Outcome.Should().Be(StagedCommitOutcomeKind.NotPermitted);
        _document.State.Should().Be(StagedSubmissionState.Staged);
        _writes.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "a supervised curator's own staged item goes to review even if it was not recorded as supervised, and is recorded so")]
    public async Task OwnUnflaggedItemGoesToReview()
    {
        // Arrange
        _document = Staged(supervised: false);
        var sut = _mocker.CreateInstance<StagedSubmissionCommitter>();

        // Act
        var outcome = await sut.SubmitForSupervisorReview(_document.Id, null, _document.Submitter.Subject, PodcastEpisode(), null);

        // Assert
        outcome.Outcome.Should().Be(StagedCommitOutcomeKind.AwaitingSupervisorReview);
        _document.Submitter.Supervised.Should().BeTrue();
        _document.Submitter.Permission.Should().Be("curate:supervised");
        _writeCalls.Should().Be(0);
    }

    [Fact(DisplayName = "a supervisor outside the captured supervisor list may not approve, and nothing is committed")]
    public async Task SupervisorOutsideListCannotApprove()
    {
        // Arrange
        _document = AwaitingReview(supervisors: [_fixture.Create<string>()]);
        var sut = _mocker.CreateInstance<StagedSubmissionCommitter>();

        // Act
        var outcome = await sut.ApproveSupervisorReview(_document.Id, null, _fixture.Create<string>(), false, new IndexingContext());

        // Assert
        outcome.Outcome.Should().Be(StagedCommitOutcomeKind.NotPermitted);
        _writeCalls.Should().Be(0);
    }

    [Fact(DisplayName = "an admin may approve an item whoever its recorded supervisors are")]
    public async Task AdminMayApproveOutsideList()
    {
        // Arrange
        _document = AwaitingReview(supervisors: [_fixture.Create<string>()]);
        var sut = _mocker.CreateInstance<StagedSubmissionCommitter>();

        // Act
        var outcome = await sut.ApproveSupervisorReview(_document.Id, null, _fixture.Create<string>(), true, new IndexingContext());

        // Assert
        outcome.Outcome.Should().Be(StagedCommitOutcomeKind.Committed);
    }

    [Theory(DisplayName = "an item naming supervisors may be returned by one not named only if they are an admin")]
    [InlineData(true, StagedCommitOutcomeKind.Returned)]
    [InlineData(false, StagedCommitOutcomeKind.NotPermitted)]
    public async Task ReturnOutsideListNeedsAdmin(bool isAdmin, StagedCommitOutcomeKind expected)
    {
        // Arrange
        _document = AwaitingReview(supervisors: [_fixture.Create<string>()]);
        var sut = _mocker.CreateInstance<StagedSubmissionCommitter>();

        // Act
        var outcome = await sut.ReturnSupervisorReview(_document.Id, null, _fixture.Create<string>(), isAdmin, "Wrong parent");

        // Assert
        outcome.Outcome.Should().Be(expected);
    }

    [Fact(DisplayName = "an approved item runs the normal commit with the decision the supervised curator stored")]
    public async Task ApprovalRunsNormalCommit()
    {
        // Arrange
        var supervisor = _fixture.Create<string>();
        _document = AwaitingReview(supervisors: [supervisor]);
        var sut = _mocker.CreateInstance<StagedSubmissionCommitter>();

        // Act
        var outcome = await sut.ApproveSupervisorReview(_document.Id, null, supervisor, false, new IndexingContext());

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
        var outcome = await sut.ReturnSupervisorReview(_document.Id, null, supervisor, false, "Wrong parent");

        // Assert
        outcome.Outcome.Should().Be(StagedCommitOutcomeKind.Returned);
        _document.State.Should().Be(StagedSubmissionState.Staged);
        _document.Decision.Should().BeNull();
        _writeCalls.Should().Be(0);
    }

    [Fact(DisplayName = "a supervisor's return keeps who returned the item, when (UTC), and the trimmed reason, so the submitter can see why it came back (#1702)")]
    public async Task ReturnKeepsWhoWhenAndWhy()
    {
        // Arrange
        var supervisor = _fixture.Create<string>();
        _document = AwaitingReview(supervisors: [supervisor]);
        _document.Returns = [];
        var sut = _mocker.CreateInstance<StagedSubmissionCommitter>();
        var before = DateTime.UtcNow;

        // Act
        await sut.ReturnSupervisorReview(_document.Id, null, supervisor, false, "  Wrong parent  ");

        // Assert
        var entry = _document.Returns.Should().ContainSingle().Subject;
        entry.ReturnedBySubject.Should().Be(supervisor);
        entry.Reason.Should().Be("Wrong parent");
        entry.ReturnedAt.Kind.Should().Be(DateTimeKind.Utc);
        entry.ReturnedAt.Should().BeOnOrAfter(before).And.BeOnOrBefore(DateTime.UtcNow);
    }

    [Fact(DisplayName = "returning an item needs a reason")]
    public async Task ReturnNeedsReason()
    {
        // Arrange
        _document = AwaitingReview(supervisors: []);
        var sut = _mocker.CreateInstance<StagedSubmissionCommitter>();

        // Act
        var outcome = await sut.ReturnSupervisorReview(_document.Id, null, _fixture.Create<string>(), false, "  ");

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
        var outcome = await sut.ApproveSupervisorReview(_document.Id, null, _fixture.Create<string>(), false, new IndexingContext());

        // Assert
        outcome.Outcome.Should().Be(StagedCommitOutcomeKind.NotStaged);
        _writeCalls.Should().Be(0);
    }

    [Fact(DisplayName = "a supervised submission cannot be committed directly, even while it is still Staged, and nothing is written")]
    public async Task SupervisedSubmissionCannotBeCommittedDirectly()
    {
        // Arrange
        _document = Staged(supervised: true);
        var sut = _mocker.CreateInstance<StagedSubmissionCommitter>();

        // Act
        var outcome = await sut.Commit(_document.Id, null, PodcastEpisode(), _subject, new IndexingContext());

        // Assert
        outcome.Outcome.Should().Be(StagedCommitOutcomeKind.NotPermitted);
        _writes.Should().BeEmpty();
        _writeCalls.Should().Be(0);
        _document.State.Should().Be(StagedSubmissionState.Staged);
    }

    [Theory(DisplayName = "a supervised submitter's stage-only Discovery pick is committed directly by their supervisor, or by an admin")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task StageOnlyPickIsCommittedByItsSupervisor(bool isAdmin)
    {
        // Arrange
        var supervisor = _fixture.Create<string>();
        _document = Staged(supervised: true);
        _document.SupervisorCreates = true;
        _document.Submitter.SupervisorSubjects = [supervisor];
        var actor = isAdmin ? _fixture.Create<string>() : supervisor;
        var sut = _mocker.CreateInstance<StagedSubmissionCommitter>();

        // Act
        var outcome = await sut.CommitAsSupervisor(_document.Id, null, PodcastEpisode(), actor, isAdmin, new IndexingContext());

        // Assert
        outcome.Outcome.Should().Be(StagedCommitOutcomeKind.Committed);
    }

    [Theory(DisplayName = "a stage-only Discovery pick is not committed by someone else's supervisor or an ordinary commit, and a supervised item without the marker still needs an approval")]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public async Task StageOnlyPickKeepsTheSupervisorLimit(bool supervisorCreates, bool ordinaryCommit)
    {
        // Arrange
        _document = Staged(supervised: true);
        _document.SupervisorCreates = supervisorCreates ? true : null;
        _document.Submitter.SupervisorSubjects = [_fixture.Create<string>()];
        var actor = supervisorCreates ? _fixture.Create<string>() : _document.Submitter.SupervisorSubjects[0];
        var sut = _mocker.CreateInstance<StagedSubmissionCommitter>();

        // Act
        var outcome = ordinaryCommit
            ? await sut.Commit(_document.Id, null, PodcastEpisode(), actor, new IndexingContext())
            : await sut.CommitAsSupervisor(_document.Id, null, PodcastEpisode(), actor, false, new IndexingContext());

        // Assert
        outcome.Outcome.Should().Be(StagedCommitOutcomeKind.NotPermitted);
        _writeCalls.Should().Be(0);
    }

    [Fact(DisplayName = "a refused approval of a supervised submission returns it to AwaitingSupervisorReview with its decision, so the supervisor gate holds")]
    public async Task RefusedApprovalKeepsSupervisorGate()
    {
        // Arrange
        var supervisor = _fixture.Create<string>();
        _document = AwaitingReview(supervisors: [supervisor]);
        _writeResult = StagedCommitWriteResult.Rejected("The child could not be filed.");
        var sut = _mocker.CreateInstance<StagedSubmissionCommitter>();

        // Act
        var outcome = await sut.ApproveSupervisorReview(_document.Id, null, supervisor, false, new IndexingContext());

        // Assert
        outcome.Outcome.Should().Be(StagedCommitOutcomeKind.Rejected);
        _document.State.Should().Be(StagedSubmissionState.AwaitingSupervisorReview);
        _document.Decision.Should().NotBeNull();
        _document.Commit.Should().BeNull();
    }

    [Theory(DisplayName = "a commit of each kind under each parent mode returns Committed with that parent id, the child id and ParentCreated")]
    [InlineData(ContentKind.TvShowEpisode, StagedSubmissionParentKind.TvShow, false)]
    [InlineData(ContentKind.TvShowEpisode, StagedSubmissionParentKind.TvShow, true)]
    [InlineData(ContentKind.NewsReport, StagedSubmissionParentKind.NewsOrganisation, false)]
    [InlineData(ContentKind.NewsReport, StagedSubmissionParentKind.NewsOrganisation, true)]
    [InlineData(ContentKind.NewsReport, StagedSubmissionParentKind.NewsShow, false)]
    [InlineData(ContentKind.Film, null, false)]
    public async Task CommitOutcomeCarriesParentAndChild(ContentKind kind, StagedSubmissionParentKind? parentKind, bool newParent)
    {
        // Arrange
        var existingParent = _fixture.Create<Guid>();
        _document = Staged();
        var decision = new StagedSubmissionDecision
        {
            Kind = kind,
            ParentKind = parentKind,
            ParentId = kind == ContentKind.Film || newParent ? null : existingParent,
            NewParentName = newParent ? _fixture.Create<string>() : null
        };
        if (!newParent && kind != ContentKind.Film)
        {
            var match = parentKind switch
            {
                StagedSubmissionParentKind.TvShow => CatalogueParentMatch.For(_fixture.Build<TvShow>().With(x => x.Removed, false).Create()),
                StagedSubmissionParentKind.NewsOrganisation => CatalogueParentMatch.For(_fixture.Build<NewsOrganisation>().With(x => x.Removed, false).Create()),
                _ => CatalogueParentMatch.For(_fixture.Build<NewsShow>().With(x => x.Removed, false).Create())
            };
            _mocker.GetMock<ICatalogueParentLookup>()
                .Setup(x => x.FindById(It.IsAny<CatalogueParentKind>(), existingParent))
                .ReturnsAsync(match);
        }

        _writeResult = StagedCommitWriteResult.Written(parentCreated: newParent);
        var sut = _mocker.CreateInstance<StagedSubmissionCommitter>();

        // Act
        var outcome = await sut.Commit(_document.Id, null, decision, _subject, new IndexingContext());

        // Assert
        var request = _writeRequests.Should().ContainSingle().Subject;
        outcome.Outcome.Should().Be(StagedCommitOutcomeKind.Committed);
        outcome.Kind.Should().Be(kind);
        outcome.ParentId.Should().Be(request.ParentId);
        outcome.ChildId.Should().Be(request.ChildId);
        outcome.ParentCreated.Should().Be(newParent);
        request.NewParent.Should().Be(newParent);
        if (kind == ContentKind.Film)
        {
            outcome.ParentId.Should().BeNull();
        }
        else if (!newParent)
        {
            outcome.ParentId.Should().Be(existingParent);
        }
    }

    [Fact(DisplayName = "a committed item runs the post-commit index and hero steps with its kind, parent and child ids, and records each step that ran")]
    public async Task CommittedItemRunsPostCommitSteps()
    {
        // Arrange
        _document = Staged();
        _mocker.GetMock<IStagedSubmissionPostCommit>()
            .Setup(x => x.RunAsync(It.IsAny<StagedCommittedItem>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new StagedPostCommitResult(Indexed: true, HeroChecked: true));
        var sut = _mocker.CreateInstance<StagedSubmissionCommitter>();

        // Act
        var outcome = await sut.Commit(_document.Id, null, PodcastEpisode(), _subject, new IndexingContext());

        // Assert
        outcome.Outcome.Should().Be(StagedCommitOutcomeKind.Committed);
        _mocker.GetMock<IStagedSubmissionPostCommit>().Verify(
            x => x.RunAsync(
                It.Is<StagedCommittedItem>(i => i.Kind == ContentKind.Episode && i.ParentId == _podcast.Id && i.ChildId == outcome.ChildId),
                It.IsAny<CancellationToken>()),
            Times.Once);
        _document.Commit!.Steps.Should().Contain("indexed");
        _document.Commit.Steps.Should().Contain("heroChecked");
    }

    [Fact(DisplayName = "a post-commit step that throws leaves the item Committed with its outcome and ids unchanged")]
    public async Task PostCommitFailureLeavesCommitted()
    {
        // Arrange
        _document = Staged();
        _mocker.GetMock<IStagedSubmissionPostCommit>()
            .Setup(x => x.RunAsync(It.IsAny<StagedCommittedItem>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("The search service is down."));
        var sut = _mocker.CreateInstance<StagedSubmissionCommitter>();

        // Act
        var outcome = await sut.Commit(_document.Id, null, PodcastEpisode(), _subject, new IndexingContext());

        // Assert
        outcome.Outcome.Should().Be(StagedCommitOutcomeKind.Committed);
        outcome.ChildId.Should().Be(_document.Commit!.ChildId);
        _document.State.Should().Be(StagedSubmissionState.Committed);
        _document.Commit.Steps.Should().NotContain("indexed");
    }

    [Fact(DisplayName = "a refused write runs no post-commit step, because nothing was written to the catalogue")]
    public async Task RefusedWriteRunsNoPostCommit()
    {
        // Arrange
        _document = Staged();
        _writeResult = StagedCommitWriteResult.Rejected("A language decision is still required.");
        var sut = _mocker.CreateInstance<StagedSubmissionCommitter>();

        // Act
        await sut.Commit(_document.Id, null, PodcastEpisode(), _subject, new IndexingContext());

        // Assert
        _mocker.GetMock<IStagedSubmissionPostCommit>().Verify(
            x => x.RunAsync(It.IsAny<StagedCommittedItem>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    private StagedSubmissionDecision NewPodcastParentEpisode() => new()
    {
        Kind = ContentKind.Episode,
        ParentKind = StagedSubmissionParentKind.Podcast,
        NewParentName = "Synthetic Show"
    };

    [Fact(DisplayName = "a writer that throws after the new parent was written keeps the Committing lease and returns Rejected carrying the allocated parent id as created, so a bulk commit can share it")]
    public async Task ThrowAfterParentWriteReportsTheParent()
    {
        // Arrange
        _document = Staged();
        _mocker.GetMock<IStagedSubmissionCommitWriter>()
            .Setup(x => x.Write(It.IsAny<StagedCommitWriteRequest>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("synthetic failure"));
        // The parent exists under its pre-allocated id.
        _mocker.GetMock<IPodcastRepository>()
            .Setup(x => x.GetPodcast(It.IsAny<Guid>()))
            .ReturnsAsync(_podcast);
        var sut = _mocker.CreateInstance<StagedSubmissionCommitter>();

        // Act
        var outcome = await sut.Commit(_document.Id, null, NewPodcastParentEpisode(), _subject, new IndexingContext());

        // Assert
        outcome.Outcome.Should().Be(StagedCommitOutcomeKind.Rejected);
        outcome.ParentCreated.Should().BeTrue();
        outcome.ParentId.Should().Be(_document.Commit!.ParentId);
        outcome.ChildId.Should().Be(_document.Commit.ChildId);
        _document.State.Should().Be(StagedSubmissionState.Committing);
        _mocker.GetMock<ILogger<StagedSubmissionCommitter>>().Verify(
            l => l.Log(LogLevel.Error, It.IsAny<EventId>(), It.IsAny<It.IsAnyType>(), It.IsAny<Exception>(),
                It.IsAny<Func<It.IsAnyType, Exception?, string>>()), Times.Once);
    }

    [Fact(DisplayName = "a writer that throws before the new parent was written still throws and reports no parent, so nothing is shared")]
    public async Task ThrowBeforeParentWritePropagates()
    {
        // Arrange
        _document = Staged();
        _mocker.GetMock<IStagedSubmissionCommitWriter>()
            .Setup(x => x.Write(It.IsAny<StagedCommitWriteRequest>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("synthetic failure"));
        _mocker.GetMock<IPodcastRepository>()
            .Setup(x => x.GetPodcast(It.IsAny<Guid>()))
            .ReturnsAsync((Podcast?)null);
        var sut = _mocker.CreateInstance<StagedSubmissionCommitter>();

        // Act
        var act = () => sut.Commit(_document.Id, null, NewPodcastParentEpisode(), _subject, new IndexingContext());

        // Assert
        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("synthetic failure");
    }

    [Fact(DisplayName = "a writer that throws when the commit has no new parent still throws: an existing parent is never reported as created")]
    public async Task ThrowWithExistingParentPropagates()
    {
        // Arrange
        _document = Staged();
        _mocker.GetMock<IStagedSubmissionCommitWriter>()
            .Setup(x => x.Write(It.IsAny<StagedCommitWriteRequest>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("synthetic failure"));
        // The parent exists, so only the absence of a new parent makes the exception propagate.
        _mocker.GetMock<IPodcastRepository>()
            .Setup(x => x.GetPodcast(It.IsAny<Guid>()))
            .ReturnsAsync(_podcast);
        var sut = _mocker.CreateInstance<StagedSubmissionCommitter>();

        // Act
        var act = () => sut.Commit(_document.Id, null, PodcastEpisode(), _subject, new IndexingContext());

        // Assert
        await act.Should().ThrowAsync<InvalidOperationException>();
        _mocker.GetMock<ICatalogueParentLookup>().Verify(
            x => x.FindById(It.IsAny<CatalogueParentKind>(), It.IsAny<Guid>()), Times.Never);
    }

    private StagedSubmissionDecision NewCatalogueParentEpisode(ContentKind kind, StagedSubmissionParentKind parentKind) => new()
    {
        Kind = kind,
        ParentKind = parentKind,
        NewParentName = "Synthetic Parent"
    };

    private void WriterThrows(Exception exception) => _mocker.GetMock<IStagedSubmissionCommitWriter>()
        .Setup(x => x.Write(It.IsAny<StagedCommitWriteRequest>(), It.IsAny<CancellationToken>()))
        .ThrowsAsync(exception);

    [Theory(DisplayName = "a writer that throws after a new TV show or news organisation parent was written returns Rejected with that parent as created, found through the catalogue lookup of the matching kind")]
    [InlineData(ContentKind.TvShowEpisode, StagedSubmissionParentKind.TvShow, CatalogueParentKind.TvShow)]
    [InlineData(ContentKind.NewsReport, StagedSubmissionParentKind.NewsOrganisation, CatalogueParentKind.NewsOrganisation)]
    public async Task ThrowAfterCatalogueParentWriteReportsTheParent(
        ContentKind kind, StagedSubmissionParentKind parentKind, CatalogueParentKind lookupKind)
    {
        // Arrange
        _document = Staged();
        WriterThrows(new InvalidOperationException("synthetic failure"));
        CatalogueParentMatch match = lookupKind == CatalogueParentKind.TvShow
            ? CatalogueParentMatch.For(_fixture.Build<TvShow>().With(x => x.Removed, false).Create())
            : CatalogueParentMatch.For(_fixture.Build<NewsOrganisation>().With(x => x.Removed, false).Create());
        _mocker.GetMock<ICatalogueParentLookup>()
            .Setup(x => x.FindById(lookupKind, It.IsAny<Guid>()))
            .ReturnsAsync(match);
        var sut = _mocker.CreateInstance<StagedSubmissionCommitter>();

        // Act
        var outcome = await sut.Commit(_document.Id, null, NewCatalogueParentEpisode(kind, parentKind), _subject, new IndexingContext());

        // Assert
        outcome.Outcome.Should().Be(StagedCommitOutcomeKind.Rejected);
        outcome.ParentCreated.Should().BeTrue();
        outcome.ParentId.Should().Be(_document.Commit!.ParentId);
        _document.State.Should().Be(StagedSubmissionState.Committing);
        _mocker.GetMock<ICatalogueParentLookup>().Verify(x => x.FindById(lookupKind, _document.Commit.ParentId!.Value), Times.Once);
    }

    [Theory(DisplayName = "a writer that throws when the new TV show or news organisation parent is not in the catalogue still throws, so nothing is reported as created")]
    [InlineData(ContentKind.TvShowEpisode, StagedSubmissionParentKind.TvShow)]
    [InlineData(ContentKind.NewsReport, StagedSubmissionParentKind.NewsOrganisation)]
    public async Task ThrowBeforeCatalogueParentWritePropagates(ContentKind kind, StagedSubmissionParentKind parentKind)
    {
        // Arrange
        _document = Staged();
        WriterThrows(new InvalidOperationException("synthetic failure"));
        _mocker.GetMock<ICatalogueParentLookup>()
            .Setup(x => x.FindById(It.IsAny<CatalogueParentKind>(), It.IsAny<Guid>()))
            .ReturnsAsync((CatalogueParentMatch?)null);
        var sut = _mocker.CreateInstance<StagedSubmissionCommitter>();

        // Act
        var act = () => sut.Commit(_document.Id, null, NewCatalogueParentEpisode(kind, parentKind), _subject, new IndexingContext());

        // Assert
        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("synthetic failure");
    }

    [Fact(DisplayName = "when the parent existence check itself throws, the original writer exception is rethrown, not the lookup's")]
    public async Task ThrowingLookupRethrowsTheWriterException()
    {
        // Arrange
        _document = Staged();
        WriterThrows(new InvalidOperationException("writer failure"));
        _mocker.GetMock<IPodcastRepository>()
            .Setup(x => x.GetPodcast(It.IsAny<Guid>()))
            .ThrowsAsync(new TimeoutException("lookup failure"));
        var sut = _mocker.CreateInstance<StagedSubmissionCommitter>();

        // Act
        var act = () => sut.Commit(_document.Id, null, NewPodcastParentEpisode(), _subject, new IndexingContext());

        // Assert
        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("writer failure");
    }

    [Fact(DisplayName = "a cancelled writer is never swallowed into a Rejected outcome, and the parent is not looked up")]
    public async Task CancelledWriterPropagatesWithoutLookup()
    {
        // Arrange
        _document = Staged();
        WriterThrows(new OperationCanceledException());
        var sut = _mocker.CreateInstance<StagedSubmissionCommitter>();

        // Act
        var act = () => sut.Commit(_document.Id, null, NewPodcastParentEpisode(), _subject, new IndexingContext());

        // Assert
        await act.Should().ThrowAsync<OperationCanceledException>();
        _mocker.GetMock<IPodcastRepository>().Verify(x => x.GetPodcast(It.IsAny<Guid>()), Times.Never);
    }

    [Fact(DisplayName = "a cancellation raised by the parent existence check is never swallowed: it propagates instead of the writer exception")]
    public async Task CancelledLookupPropagates()
    {
        // Arrange
        _document = Staged();
        WriterThrows(new InvalidOperationException("writer failure"));
        _mocker.GetMock<IPodcastRepository>()
            .Setup(x => x.GetPodcast(It.IsAny<Guid>()))
            .ThrowsAsync(new OperationCanceledException());
        var sut = _mocker.CreateInstance<StagedSubmissionCommitter>();

        // Act
        var act = () => sut.Commit(_document.Id, null, NewPodcastParentEpisode(), _subject, new IndexingContext());

        // Assert
        await act.Should().ThrowAsync<OperationCanceledException>();
    }

    [Fact(DisplayName = "after a throw that wrote the new parent, a retry once the lease expires resumes under the same parent and child ids")]
    public async Task RetryAfterThrowResumesOnTheWrittenParent()
    {
        // Arrange
        _document = Staged();
        var throwing = true;
        _mocker.GetMock<IStagedSubmissionCommitWriter>()
            .Setup(x => x.Write(It.IsAny<StagedCommitWriteRequest>(), It.IsAny<CancellationToken>()))
            .Callback<StagedCommitWriteRequest, CancellationToken>((request, _) => _writeRequests.Add(request))
            .Returns(() => throwing
                ? throw new InvalidOperationException("synthetic failure")
                : Task.FromResult(StagedCommitWriteResult.Written(parentCreated: true)));
        _mocker.GetMock<IPodcastRepository>()
            .Setup(x => x.GetPodcast(It.IsAny<Guid>()))
            .ReturnsAsync(_podcast);
        var sut = _mocker.CreateInstance<StagedSubmissionCommitter>();
        var thrown = await sut.Commit(_document.Id, null, NewPodcastParentEpisode(), _subject, new IndexingContext());
        _document.Commit!.StartedAt = DateTime.UtcNow - StagedSubmissionCommitter.CommitLease - TimeSpan.FromMinutes(1);
        throwing = false;

        // Act
        var retried = await sut.Commit(_document.Id, null, null, _subject, new IndexingContext());

        // Assert
        retried.Outcome.Should().Be(StagedCommitOutcomeKind.Committed);
        retried.ParentId.Should().Be(thrown.ParentId);
        retried.ChildId.Should().Be(thrown.ChildId);
        _writeRequests.Should().HaveCount(2).And.OnlyContain(r => r.ParentId == thrown.ParentId && r.ChildId == thrown.ChildId);
    }

    private const string SpotifyUrl = "https://open.spotify.com/episode/4abcXYZ";
    private const string AppleUrl = "https://podcasts.apple.com/gb/podcast/show/id100?i=200";
    private const string YouTubeUrl = "https://www.youtube.com/watch?v=abcdefghijk";

    [Fact(DisplayName =
        "committing a staged item with Spotify, Apple and YouTube URLs attaches every stored URL, not only the submitted one (#1686)")]
    public async Task EveryStoredUrlIsAttachedAtCommit()
    {
        // Arrange
        _document = Staged(storedUrls: [SpotifyUrl, AppleUrl, YouTubeUrl]);
        var sut = _mocker.CreateInstance<StagedSubmissionCommitter>();

        // Act
        var outcome = await sut.Commit(_document.Id, _etag, PodcastEpisode(), _subject, new IndexingContext());

        // Assert
        outcome.Outcome.Should().Be(StagedCommitOutcomeKind.Committed);
        _attachedUrls.Should().Equal(new Uri(AppleUrl), new Uri(YouTubeUrl));
        outcome.Urls.Should().HaveCount(2).And.OnlyContain(u => u.Outcome == StagedSubmissionUrlOutcome.Attached);
        outcome.Urls!.Select(u => u.Url).Should().Equal(AppleUrl, YouTubeUrl);
        _document.Commit!.Urls.Should().BeEquivalentTo(outcome.Urls);
    }

    [Fact(DisplayName =
        "a stored URL that already belongs to a different item is reported as a Conflict for that URL only: the other URLs are still attached and the commit stands (#1686)")]
    public async Task ConflictIsReportedPerUrlAndDoesNotAbortTheOthers()
    {
        // Arrange
        _document = Staged(storedUrls: [SpotifyUrl, AppleUrl, YouTubeUrl]);
        _mocker.GetMock<ICatalogueOwnershipGuard>()
            .Setup(x => x.FindOwner(It.Is<Uri>(u => u.Host == "podcasts.apple.com"), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new CatalogueServiceUrlOwner(
                ContentKind.Episode.ToString(), _fixture.Create<string>(), PlayableId: _fixture.Create<Guid>()));
        var sut = _mocker.CreateInstance<StagedSubmissionCommitter>();

        // Act
        var outcome = await sut.Commit(_document.Id, _etag, PodcastEpisode(), _subject, new IndexingContext());

        // Assert
        outcome.Outcome.Should().Be(StagedCommitOutcomeKind.Committed);
        outcome.Urls!.Single(u => u.Url == AppleUrl).Outcome.Should().Be(StagedSubmissionUrlOutcome.Conflict);
        outcome.Urls!.Single(u => u.Url == YouTubeUrl).Outcome.Should().Be(StagedSubmissionUrlOutcome.Attached);
        _attachedUrls.Should().Equal(new Uri(YouTubeUrl));
        _document.State.Should().Be(StagedSubmissionState.Committed);
    }

    [Fact(DisplayName =
        "a stored URL that cannot be attached (not matched, failed or invalid) is reported for that URL and never undoes the commit (#1686)")]
    public async Task UnattachableUrlsAreReportedPerUrl()
    {
        // Arrange
        _document = Staged(storedUrls: [SpotifyUrl, AppleUrl, YouTubeUrl, "not a url"]);
        _attachResults[new Uri(AppleUrl)] = StagedSubmissionUrlOutcome.NotMatched;
        _attachResults[new Uri(YouTubeUrl)] = StagedSubmissionUrlOutcome.Failed;
        var sut = _mocker.CreateInstance<StagedSubmissionCommitter>();

        // Act
        var outcome = await sut.Commit(_document.Id, _etag, PodcastEpisode(), _subject, new IndexingContext());

        // Assert
        outcome.Outcome.Should().Be(StagedCommitOutcomeKind.Committed);
        outcome.Urls!.Select(u => (u.Url, u.Outcome)).Should().Equal(
            (AppleUrl, StagedSubmissionUrlOutcome.NotMatched),
            (YouTubeUrl, StagedSubmissionUrlOutcome.Failed),
            ("not a url", StagedSubmissionUrlOutcome.Failed));
        _document.State.Should().Be(StagedSubmissionState.Committed);
    }

    [Fact(DisplayName =
        "a writer that throws while attaching one stored URL does not stop the other URLs or the commit (#1686)")]
    public async Task ThrowingAttachDoesNotAbortTheOthers()
    {
        // Arrange
        _document = Staged(storedUrls: [SpotifyUrl, AppleUrl, YouTubeUrl]);
        _mocker.GetMock<IStagedSubmissionCommitWriter>()
            .Setup(x => x.AttachUrl(It.IsAny<StagedCommitWriteRequest>(), new Uri(AppleUrl), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("boom"));
        var sut = _mocker.CreateInstance<StagedSubmissionCommitter>();

        // Act
        var outcome = await sut.Commit(_document.Id, _etag, PodcastEpisode(), _subject, new IndexingContext());

        // Assert
        outcome.Outcome.Should().Be(StagedCommitOutcomeKind.Committed);
        outcome.Urls!.Single(u => u.Url == AppleUrl).Outcome.Should().Be(StagedSubmissionUrlOutcome.Failed);
        outcome.Urls!.Single(u => u.Url == YouTubeUrl).Outcome.Should().Be(StagedSubmissionUrlOutcome.Attached);
    }

    [Fact(DisplayName =
        "a commit of an item with a single stored URL is unchanged: nothing is attached and no URL outcome is returned or stored (#1686)")]
    public async Task SingleUrlCommitIsUnchanged()
    {
        // Arrange
        _document = Staged();
        var sut = _mocker.CreateInstance<StagedSubmissionCommitter>();

        // Act
        var outcome = await sut.Commit(_document.Id, _etag, PodcastEpisode(), _subject, new IndexingContext());

        // Assert
        outcome.Outcome.Should().Be(StagedCommitOutcomeKind.Committed);
        outcome.Urls.Should().BeNull();
        _document.Commit!.Urls.Should().BeNull();
        _attachedUrls.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "a retry of a Committed multi-URL item returns AlreadyCommitted with the stored per-URL outcomes and attaches nothing again (#1686)")]
    public async Task RetryOfCommittedReturnsStoredUrlOutcomesWithoutReattaching()
    {
        // Arrange
        _document = Staged(storedUrls: [SpotifyUrl, AppleUrl]);
        _document.State = StagedSubmissionState.Committed;
        _document.Commit = Allocation(startedAgo: TimeSpan.FromMinutes(30), parentId: _podcast.Id);
        _document.Commit.Urls =
        [
            new StagedSubmissionCommitUrl { Url = AppleUrl, Outcome = StagedSubmissionUrlOutcome.Conflict, Message = "taken" }
        ];
        var sut = _mocker.CreateInstance<StagedSubmissionCommitter>();

        // Act
        var outcome = await sut.Commit(_document.Id, null, PodcastEpisode(), _subject, new IndexingContext());

        // Assert
        outcome.Outcome.Should().Be(StagedCommitOutcomeKind.AlreadyCommitted);
        outcome.Urls.Should().BeEquivalentTo(_document.Commit.Urls);
        _attachedUrls.Should().BeEmpty();
        _writeCalls.Should().Be(0);
    }

    [Fact(DisplayName =
        "resuming a commit that crashed after attaching a URL reports that URL Attached from its owner, without writing it again (#1686)")]
    public async Task ResumeReportsAlreadyAttachedUrlWithoutWritingAgain()
    {
        // Arrange
        _document = Staged(storedUrls: [SpotifyUrl, AppleUrl]);
        _document.State = StagedSubmissionState.Committing;
        _document.Decision = PodcastEpisode();
        _document.Commit = Allocation(startedAgo: TimeSpan.FromMinutes(10), parentId: _podcast.Id);
        var ownChild = _document.Commit.ChildId;
        var owner = new CatalogueServiceUrlOwner(ContentKind.Episode.ToString(), _fixture.Create<string>(), PlayableId: ownChild);
        _mocker.GetMock<ICatalogueOwnershipGuard>()
            .Setup(x => x.FindOwner(It.IsAny<Uri>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(owner);
        _writeResult = StagedCommitWriteResult.Exists(ownChild);
        var sut = _mocker.CreateInstance<StagedSubmissionCommitter>();

        // Act
        var outcome = await sut.Commit(_document.Id, null, null, _subject, new IndexingContext());

        // Assert
        outcome.Outcome.Should().Be(StagedCommitOutcomeKind.Committed);
        outcome.Urls.Should().ContainSingle().Which.Should().Match<StagedSubmissionCommitUrl>(
            u => u.Url == AppleUrl && u.Outcome == StagedSubmissionUrlOutcome.Attached);
        _attachedUrls.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "a URL of a different service than the submitted one is attached whichever service was submitted first: an Apple submit attaches its Spotify and YouTube URLs (#1686)")]
    public async Task ExtraUrlsOfOtherServicesAreAttachedWhateverWasSubmittedFirst()
    {
        // Arrange
        _document = Staged(new Uri(AppleUrl), storedUrls: [AppleUrl, SpotifyUrl, YouTubeUrl]);
        var sut = _mocker.CreateInstance<StagedSubmissionCommitter>();

        // Act
        var outcome = await sut.Commit(_document.Id, _etag, PodcastEpisode(), _subject, new IndexingContext());

        // Assert
        outcome.Outcome.Should().Be(StagedCommitOutcomeKind.Committed);
        _attachedUrls.Should().Equal(new Uri(SpotifyUrl), new Uri(YouTubeUrl));
    }

    [Fact(DisplayName =
        "a URL stored twice is attached once, and the submitted URL inside the stored list is not attached again (#1686)")]
    public async Task DuplicateAndSubmittedUrlsInTheStoredListAreAttachedOnce()
    {
        // Arrange
        _document = Staged(storedUrls: [SpotifyUrl, AppleUrl, AppleUrl, SpotifyUrl, YouTubeUrl, AppleUrl]);
        var sut = _mocker.CreateInstance<StagedSubmissionCommitter>();

        // Act
        var outcome = await sut.Commit(_document.Id, _etag, PodcastEpisode(), _subject, new IndexingContext());

        // Assert
        _attachedUrls.Should().Equal(new Uri(AppleUrl), new Uri(YouTubeUrl));
        outcome.Urls!.Select(u => u.Url).Should().Equal(AppleUrl, YouTubeUrl);
    }

    [Fact(DisplayName =
        "an item whose stored URL list is empty commits without attaching or storing any URL outcome, and without renewing its lease (#1686)")]
    public async Task EmptyStoredUrlListCommitsUnchanged()
    {
        // Arrange
        _document = Staged(storedUrls: []);
        var sut = _mocker.CreateInstance<StagedSubmissionCommitter>();

        // Act
        var outcome = await sut.Commit(_document.Id, _etag, PodcastEpisode(), _subject, new IndexingContext());

        // Assert
        outcome.Outcome.Should().Be(StagedCommitOutcomeKind.Committed);
        outcome.Urls.Should().BeNull();
        _document.Commit!.Urls.Should().BeNull();
        _attachedUrls.Should().BeEmpty();
        _writes.Select(w => w.State).Should().Equal(StagedSubmissionState.Committing, StagedSubmissionState.Committed);
    }

    [Fact(DisplayName =
        "the Committing lease is renewed with an ETag-guarded write before the extra URLs are attached, so a slow attach cannot outlive it (#1686)")]
    public async Task LeaseIsRenewedBeforeAttachingExtraUrls()
    {
        // Arrange
        _document = Staged(storedUrls: [SpotifyUrl, AppleUrl]);
        var sut = _mocker.CreateInstance<StagedSubmissionCommitter>();

        // Act
        await sut.Commit(_document.Id, _etag, PodcastEpisode(), _subject, new IndexingContext());

        // Assert
        _writes.Select(w => w.State).Should().Equal(
            StagedSubmissionState.Committing, StagedSubmissionState.Committing, StagedSubmissionState.Committed);
        _renewedBeforeAttach.Should().BeTrue();
    }

    [Fact(DisplayName =
        "when the lease renewal loses its ETag race another commit owns the item: nothing is attached and the outcome is Conflict (#1686)")]
    public async Task LostLeaseRenewalAttachesNothing()
    {
        // Arrange
        _document = Staged(storedUrls: [SpotifyUrl, AppleUrl]);
        _failWriteNumber = 2;
        var sut = _mocker.CreateInstance<StagedSubmissionCommitter>();

        // Act
        var outcome = await sut.Commit(_document.Id, _etag, PodcastEpisode(), _subject, new IndexingContext());

        // Assert
        outcome.Outcome.Should().Be(StagedCommitOutcomeKind.Conflict);
        _attachedUrls.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "once the attach time budget has run out no further URL is started: each is reported Failed (add later) and the commit still stands (#1686)")]
    public async Task ExhaustedAttachBudgetStartsNoFurtherUrls()
    {
        // Arrange
        _mocker.Use<IOptions<SubmitStagingOptions>>(Options.Create(new SubmitStagingOptions { Enabled = true, UrlAttachBudgetSeconds = 0 }));
        _document = Staged(storedUrls: [SpotifyUrl, AppleUrl, YouTubeUrl]);
        var sut = _mocker.CreateInstance<StagedSubmissionCommitter>();

        // Act
        var outcome = await sut.Commit(_document.Id, _etag, PodcastEpisode(), _subject, new IndexingContext());

        // Assert
        outcome.Outcome.Should().Be(StagedCommitOutcomeKind.Committed);
        outcome.Urls.Should().HaveCount(2).And.OnlyContain(u => u.Outcome == StagedSubmissionUrlOutcome.Failed);
        _attachedUrls.Should().BeEmpty();
        _document.State.Should().Be(StagedSubmissionState.Committed);
    }

    private StagedSubmission Staged(Uri? url = null, bool supervised = false, string[]? storedUrls = null) => _fixture
        .Build<StagedSubmission>()
        .With(x => x.Choices, (StagedSubmissionChoices?)null)
        .With(x => x.SubmittedUrl, url ?? new Uri(EpisodeLink))
        .With(x => x.NormalisedUrls, storedUrls ?? [StagedSubmissionUrlNormaliser.Normalise(url ?? new Uri(EpisodeLink))])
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

    [Fact(DisplayName = "a commit hands the choices saved on the item to the writer (#2253)")]
    public async Task CommitPassesTheSavedChoices()
    {
        // Arrange
        _document = Staged();
        _document.Choices = new StagedSubmissionChoices { KeepAsPodcast = true };
        var sut = _mocker.CreateInstance<StagedSubmissionCommitter>();

        // Act
        await sut.Commit(_document.Id, _etag, PodcastEpisode(), _subject, new IndexingContext());

        // Assert
        _writeRequests.Should().ContainSingle().Which.Choices.Should().BeSameAs(_document.Choices);
    }

    [Fact(DisplayName = "an item with curator choices is not committed as anything but a podcast episode (#2253)")]
    public async Task ChoicesRefuseOtherKinds()
    {
        // Arrange
        _document = Staged();
        _document.Choices = new StagedSubmissionChoices { KeepAsPodcast = true };
        var sut = _mocker.CreateInstance<StagedSubmissionCommitter>();

        // Act
        var outcome = await sut.Commit(_document.Id, _etag, TvEpisode(_fixture.Create<Guid>()), _subject,
            new IndexingContext());

        // Assert
        outcome.Outcome.Should().Be(StagedCommitOutcomeKind.InvalidDecision);
        _writeCalls.Should().Be(0);
        _writes.Should().BeEmpty();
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
