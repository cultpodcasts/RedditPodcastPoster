using Microsoft.Extensions.Logging;
using FluentAssertions;
using Moq;
using Moq.AutoMock;
using RedditPodcastPoster.Models.ContentKinds;
using RedditPodcastPoster.Models.StagedSubmissions;
using RedditPodcastPoster.PodcastServices.Abstractions.Models;
using RedditPodcastPoster.UrlSubmission.Staging;
using Xunit;

namespace RedditPodcastPoster.UrlSubmission.Tests.BusinessRules.UrlSubmission;

/// <summary>"Add all high-confidence" (#1211 / S9). All ids and URLs are synthetic.</summary>
public class StagedSubmissionBulkCommitterRules
{
    private readonly AutoMocker _mocker = new();
    private readonly List<StagedSubmission> _staged = [];
    private readonly List<(Guid Id, StagedSubmissionDecision Decision)> _commits = [];
    private readonly HashSet<Guid> _throwOn = [];
    private readonly HashSet<Guid> _refuseOn = [];
    private Guid? _parentCreatedFor;
    private Guid? _rejectedWithParentFor;
    private Guid _createdParentId;

    public StagedSubmissionBulkCommitterRules()
    {
        _mocker.GetMock<IStagedSubmissionService>()
            .Setup(s => s.List(StagedSubmissionState.Staged, null, It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => _staged);
        _mocker.GetMock<IStagedSubmissionCommitter>()
            .Setup(c => c.Commit(It.IsAny<Guid>(), It.IsAny<string?>(), It.IsAny<StagedSubmissionDecision?>(),
                It.IsAny<string>(), It.IsAny<IndexingContext>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Guid id, string? _, StagedSubmissionDecision? d, string _, IndexingContext _,
                CancellationToken _) =>
            {
                if (_throwOn.Contains(id))
                {
                    throw new InvalidOperationException("synthetic failure");
                }

                _commits.Add((id, d!));
                if (_refuseOn.Contains(id))
                {
                    return StagedCommitOutcome.Of(StagedCommitOutcomeKind.ParentRemoved, "synthetic refusal");
                }

                if (id == _rejectedWithParentFor)
                {
                    return new StagedCommitOutcome(StagedCommitOutcomeKind.Rejected, ParentId: _createdParentId,
                        ParentCreated: true, Message: "synthetic refusal");
                }

                return id == _parentCreatedFor
                    ? new StagedCommitOutcome(StagedCommitOutcomeKind.Committed, ParentId: _createdParentId,
                        ParentCreated: true)
                    : StagedCommitOutcome.Of(StagedCommitOutcomeKind.Committed);
            });
    }

    private StagedSubmission Item(
        StagedSubmissionConfidence confidence = StagedSubmissionConfidence.High,
        ContentKind kind = ContentKind.Episode,
        StagedSubmissionSource source = StagedSubmissionSource.Discovery,
        StagedSubmissionParent? parent = null,
        bool languageHold = false,
        bool identityCandidates = false)
    {
        var item = new StagedSubmission
        {
            Id = Guid.NewGuid(),
            Source = source,
            SubmittedUrl = new Uri("https://open.spotify.com/episode/synthetic"),
            Submitter = new StagedSubmissionSubmitter { Subject = "synthetic|curator", Permission = "curate" },
            Guess = new StagedSubmissionGuess { Kind = kind, Confidence = confidence },
            ProposedParent = kind == ContentKind.Film
                ? null
                : parent ?? new StagedSubmissionParent
                {
                    Mode = StagedSubmissionParentMode.Existing, Kind = StagedSubmissionParentKind.Podcast,
                    Id = Guid.NewGuid()
                },
            ETag = "\"e\""
        };
        if (languageHold)
        {
            item.Scraped.Language = new StagedSubmissionLanguage
            {
                Hold = new StagedSubmissionLanguageHold { Code = "xx" }
            };
        }

        if (identityCandidates)
        {
            item.Scraped.Identity = new StagedSubmissionIdentity
            {
                Candidates = [new StagedSubmissionIdentityCandidate { Key = "k", Title = "t", Kind = "podcast", Source = "synthetic" }]
            };
        }

        _staged.Add(item);
        return item;
    }

    private static StagedSubmissionParent NewParent(
        string name, StagedSubmissionParentKind kind = StagedSubmissionParentKind.Podcast) => new()
    {
        Mode = StagedSubmissionParentMode.New, Kind = kind,
        Draft = new StagedSubmissionParentDraft { Name = name }
    };

    private Task<IReadOnlyList<StagedBulkCommitItem>> Run() =>
        _mocker.CreateInstance<StagedSubmissionBulkCommitter>()
            .CommitHighConfidence("curator|1", false, false, new IndexingContext(), CancellationToken.None);

    [Fact(DisplayName =
        "Only High-confidence staged Discovery items with a settled parent commit, using the preselected kind and parent; Medium, Low and Website items stay staged.")]
    public async Task only_high_confidence_discovery_items_commit()
    {
        // Arrange
        var high = Item();
        Item(StagedSubmissionConfidence.Medium);
        Item(StagedSubmissionConfidence.Low);
        Item(source: StagedSubmissionSource.Website);

        // Act
        var results = await Run();

        // Assert
        _commits.Should().ContainSingle().Which.Id.Should().Be(high.Id);
        _commits[0].Decision.Kind.Should().Be(ContentKind.Episode);
        _commits[0].Decision.ParentId.Should().Be(high.ProposedParent!.Id);
        results.Count(r => r.Attempted).Should().Be(1);
    }

    [Fact(DisplayName =
        "A film needs no parent and a new-parent draft commits with the draft name, but an ambiguous parent, a language hold or identity candidates stay staged for the curator.")]
    public async Task settled_items_commit_and_undecided_ones_stay()
    {
        // Arrange
        var film = Item(kind: ContentKind.Film);
        var draft = Item(parent: new StagedSubmissionParent
        {
            Mode = StagedSubmissionParentMode.New, Kind = StagedSubmissionParentKind.Podcast,
            Draft = new StagedSubmissionParentDraft { Name = " Synthetic Show " }
        });
        Item(parent: new StagedSubmissionParent
            { Mode = StagedSubmissionParentMode.Ambiguous, Kind = StagedSubmissionParentKind.Podcast });
        Item(languageHold: true);
        Item(identityCandidates: true);

        // Act
        await Run();

        // Assert
        _commits.Select(c => c.Id).Should().BeEquivalentTo([film.Id, draft.Id]);
        _commits.Single(c => c.Id == draft.Id).Decision.NewParentName.Should().Be("Synthetic Show");
    }

    [Fact(DisplayName =
        "One bulk call commits at most MaxPerCall items; the rest stay staged and are reported as left for the next call, so a large backlog cannot run past the timeout.")]
    public async Task one_call_is_capped()
    {
        // Arrange
        for (var i = 0; i < StagedSubmissionBulkCommitter.MaxPerCall + 2; i++)
        {
            Item();
        }

        // Act
        var results = await Run();

        // Assert
        _commits.Should().HaveCount(StagedSubmissionBulkCommitter.MaxPerCall);
        results.Where(r => !r.Attempted).Should().HaveCount(2)
            .And.OnlyContain(r => r.SkippedReason == StagedSubmissionBulkCommitter.LeftForNextCall);
    }

    private void StageRefused(int count)
    {
        for (var i = 0; i < count; i++)
        {
            _refuseOn.Add(Item().Id);
        }
    }

    [Fact(DisplayName =
        "Refused items do not use up the per-call success cap: 60 persistent refusals ahead of MaxPerCall committable items still commit all of them in the one call (#1753).")]
    public async Task refusals_do_not_consume_the_success_cap()
    {
        // Arrange
        StageRefused(60);
        var committable = Enumerable.Range(0, StagedSubmissionBulkCommitter.MaxPerCall).Select(_ => Item().Id).ToList();

        // Act
        var results = await Run();

        // Assert
        results.Where(r => r.Succeeded).Select(r => r.StagedSubmissionId).Should().BeEquivalentTo(committable);
        results.Where(r => r.Attempted && !r.Succeeded).Should().HaveCount(60)
            .And.OnlyContain(r => r.Outcome!.Outcome == StagedCommitOutcomeKind.ParentRemoved);
        results.Should().NotContain(r => r.SkippedReason == StagedSubmissionBulkCommitter.LeftForNextCall);
    }

    [Fact(DisplayName =
        "The success cap still holds behind refusals: after MaxPerCall successes the remaining committable items are reported as left for the next call.")]
    public async Task success_cap_holds_behind_refusals()
    {
        // Arrange
        StageRefused(5);
        for (var i = 0; i < StagedSubmissionBulkCommitter.MaxPerCall + 3; i++)
        {
            Item();
        }

        // Act
        var results = await Run();

        // Assert
        results.Count(r => r.Succeeded).Should().Be(StagedSubmissionBulkCommitter.MaxPerCall);
        results.Where(r => !r.Attempted).Should().HaveCount(3)
            .And.OnlyContain(r => r.SkippedReason == StagedSubmissionBulkCommitter.LeftForNextCall);
    }

    [Fact(DisplayName =
        "Attempts per call are bounded: refusals beyond MaxAttemptsPerCall are not attempted, are reported as left for the next call, and every staged item appears once in the outcome list in staged order.")]
    public async Task attempts_per_call_are_bounded_and_every_item_is_reported_in_order()
    {
        // Arrange
        const int refusedBeyondCap = 10;
        StageRefused(StagedSubmissionBulkCommitter.MaxAttemptsPerCall + refusedBeyondCap);
        Item();
        var order = _staged.Select(x => x.Id).ToList();

        // Act
        var results = await Run();

        // Assert
        _commits.Should().HaveCount(StagedSubmissionBulkCommitter.MaxAttemptsPerCall);
        results.Select(r => r.StagedSubmissionId).Should().Equal(order);
        results.Where(r => !r.Attempted).Should().HaveCount(refusedBeyondCap + 1)
            .And.OnlyContain(r => r.SkippedReason == StagedSubmissionBulkCommitter.LeftForNextCall);
    }

    [Fact(DisplayName =
        "Exactly MaxPerCall committable items followed by one refused item: all commit, and the refused item is not attempted but reported as left for the next call.")]
    public async Task success_cap_boundary_with_a_refused_item_after_it()
    {
        // Arrange
        for (var i = 0; i < StagedSubmissionBulkCommitter.MaxPerCall; i++)
        {
            Item();
        }

        var refused = Item();
        _refuseOn.Add(refused.Id);

        // Act
        var results = await Run();

        // Assert
        results.Count(r => r.Succeeded).Should().Be(StagedSubmissionBulkCommitter.MaxPerCall);
        _commits.Should().NotContain(c => c.Id == refused.Id);
        results.Single(r => r.StagedSubmissionId == refused.Id).Should().Match<StagedBulkCommitItem>(r =>
            !r.Attempted && r.SkippedReason == StagedSubmissionBulkCommitter.LeftForNextCall);
    }

    [Fact(DisplayName =
        "Exactly MaxPerCall committable items and nothing else: all commit and nothing is reported as left for the next call.")]
    public async Task success_cap_boundary_with_nothing_after_it()
    {
        // Arrange
        for (var i = 0; i < StagedSubmissionBulkCommitter.MaxPerCall; i++)
        {
            Item();
        }

        // Act
        var results = await Run();

        // Assert
        results.Count(r => r.Succeeded).Should().Be(StagedSubmissionBulkCommitter.MaxPerCall);
        results.Should().NotContain(r => r.SkippedReason == StagedSubmissionBulkCommitter.LeftForNextCall);
    }

    [Fact(DisplayName =
        "When the attempt cap is hit with no success, a Warning with the stable BulkStagedCommitWindowPinned prefix is logged; a call that makes progress does not log it.")]
    public async Task pinned_window_logs_a_stable_warning()
    {
        // Arrange
        StageRefused(StagedSubmissionBulkCommitter.MaxAttemptsPerCall + 1);

        // Act
        await Run();

        // Assert
        _mocker.GetMock<ILogger<StagedSubmissionBulkCommitter>>().Verify(l => l.Log(
            LogLevel.Warning, It.IsAny<EventId>(),
            It.Is<It.IsAnyType>((v, _) => $"{v}".StartsWith(StagedSubmissionBulkCommitter.WindowPinnedLogPrefix, StringComparison.Ordinal)),
            null, It.IsAny<Func<It.IsAnyType, Exception?, string>>()), Times.Once);
    }

    [Fact(DisplayName =
        "A call that reaches the attempt cap but also commits something does not log the pinned-window warning.")]
    public async Task progress_does_not_log_the_pinned_warning()
    {
        // Arrange
        StageRefused(StagedSubmissionBulkCommitter.MaxAttemptsPerCall - 1);
        Item();

        // Act
        await Run();

        // Assert
        _mocker.GetMock<ILogger<StagedSubmissionBulkCommitter>>().Verify(l => l.Log(
            LogLevel.Warning, It.IsAny<EventId>(),
            It.Is<It.IsAnyType>((v, _) => $"{v}".StartsWith(StagedSubmissionBulkCommitter.WindowPinnedLogPrefix, StringComparison.Ordinal)),
            null, It.IsAny<Func<It.IsAnyType, Exception?, string>>()), Times.Never);
    }

    [Fact(DisplayName =
        "A supervised submitter's item is skipped with a reason and never attempted, so it cannot use up the attempt budget (only its supervisor's approval commits it).")]
    public async Task supervised_items_are_skipped()
    {
        // Arrange
        var supervised = Item();
        supervised.Submitter.Supervised = true;
        var normal = Item();

        // Act
        var results = await Run();

        // Assert
        _commits.Select(c => c.Id).Should().Equal(normal.Id);
        results.Single(r => r.StagedSubmissionId == supervised.Id).Should().Match<StagedBulkCommitItem>(r =>
            !r.Attempted && r.SkippedReason == StagedSubmissionBulkCommitter.SupervisedSkipReason);
    }

    private StagedSubmission SupervisorPick(params string[] supervisors)
    {
        var item = Item();
        item.Submitter.Supervised = true;
        item.Submitter.SupervisorSubjects = supervisors;
        item.SupervisorCreates = true;
        _mocker.GetMock<IStagedSubmissionCommitter>()
            .Setup(c => c.CommitAsSupervisor(item.Id, It.IsAny<string?>(), It.IsAny<StagedSubmissionDecision?>(),
                It.IsAny<string>(), It.IsAny<bool>(), It.IsAny<IndexingContext>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(StagedCommitOutcome.Of(StagedCommitOutcomeKind.Committed));
        return item;
    }

    [Theory(DisplayName =
        "A supervisorCreates pick is committed as a supervisor for a recorded supervisor or an admin (#2334).")]
    [InlineData("curator|1", false)]
    [InlineData("other|9", true)]
    public async Task supervisor_pick_is_committed_for_those_who_may_create_it(string recorded, bool admin)
    {
        // Arrange
        var pick = SupervisorPick(recorded);
        var sut = _mocker.CreateInstance<StagedSubmissionBulkCommitter>();

        // Act
        var results = await sut.CommitHighConfidence(
            "curator|1", true, admin, new IndexingContext(), CancellationToken.None);

        // Assert
        results.Single().Succeeded.Should().BeTrue();
        _mocker.GetMock<IStagedSubmissionCommitter>().Verify(c => c.CommitAsSupervisor(
            pick.Id, pick.ETag, It.IsAny<StagedSubmissionDecision?>(), "curator|1", admin,
            It.IsAny<IndexingContext>(), It.IsAny<CancellationToken>()), Times.Once);
        _commits.Should().BeEmpty();
    }

    [Theory(DisplayName =
        "A supervisorCreates pick comes back skipped with the reason for a caller who does not supervise, or is not one of its recorded supervisors (#2334).")]
    [InlineData("curator|1", false)]
    [InlineData("other|9", true)]
    public async Task supervisor_pick_is_skipped_for_anyone_else(string recorded, bool supervises)
    {
        // Arrange
        SupervisorPick(recorded);
        var sut = _mocker.CreateInstance<StagedSubmissionBulkCommitter>();

        // Act
        var results = await sut.CommitHighConfidence(
            "curator|1", supervises, false, new IndexingContext(), CancellationToken.None);

        // Assert
        results.Single().Attempted.Should().BeFalse();
        results.Single().SkippedReason.Should().Be(StagedSubmissionBulkCommitter.SupervisorPickSkipReason);
        _commits.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "A commit that throws counts as an attempt, not a success: it does not consume the success cap, so the committable items after it still commit.")]
    public async Task thrown_commits_do_not_consume_the_success_cap()
    {
        // Arrange
        for (var i = 0; i < 60; i++)
        {
            _throwOn.Add(Item().Id);
        }

        var committable = Enumerable.Range(0, StagedSubmissionBulkCommitter.MaxPerCall).Select(_ => Item().Id).ToList();

        // Act
        var results = await Run();

        // Assert
        results.Where(r => r.Succeeded).Select(r => r.StagedSubmissionId).Should().BeEquivalentTo(committable);
    }

    [Fact(DisplayName =
        "Only a Committed or AlreadyCommitted outcome counts as Succeeded; a refused or conflicting attempt is attempted but not a success.")]
    public void succeeded_means_committed()
    {
        // Arrange
        var id = Guid.NewGuid();

        // Act
        var committed = new StagedBulkCommitItem(id, true, StagedCommitOutcome.Of(StagedCommitOutcomeKind.Committed));
        var already = new StagedBulkCommitItem(id, true, StagedCommitOutcome.Of(StagedCommitOutcomeKind.AlreadyCommitted));
        var refused = new StagedBulkCommitItem(id, true, StagedCommitOutcome.Of(StagedCommitOutcomeKind.NotPermitted));
        var conflict = new StagedBulkCommitItem(id, true, StagedCommitOutcome.Of(StagedCommitOutcomeKind.Conflict));
        var skipped = new StagedBulkCommitItem(id, false, SkippedReason: "x");

        // Assert
        committed.Succeeded.Should().BeTrue();
        already.Succeeded.Should().BeTrue();
        refused.Succeeded.Should().BeFalse();
        conflict.Succeeded.Should().BeFalse();
        skipped.Succeeded.Should().BeFalse();
    }

    [Fact(DisplayName =
        "Two items proposing the same new parent name share one parent: the first creates it, and the second commits to that parent id instead of creating a duplicate.")]
    public async Task duplicate_new_parent_names_share_one_parent()
    {
        // Arrange
        var created = Guid.NewGuid();
        StagedSubmissionParent Draft(string name) => new()
        {
            Mode = StagedSubmissionParentMode.New, Kind = StagedSubmissionParentKind.Podcast,
            Draft = new StagedSubmissionParentDraft { Name = name }
        };
        var first = Item(parent: Draft("Synthetic Show"));
        var second = Item(parent: Draft(" synthetic show "));
        _parentCreatedFor = first.Id;
        _createdParentId = created;

        // Act
        await Run();

        // Assert
        _commits.Single(c => c.Id == first.Id).Decision.NewParentName.Should().Be("Synthetic Show");
        var secondDecision = _commits.Single(c => c.Id == second.Id).Decision;
        secondDecision.ParentId.Should().Be(created);
        secondDecision.NewParentName.Should().BeNull();
    }

    [Fact(DisplayName =
        "A failure committing one item does not stop or undo the others: the rest still commit, the failed item reports a rejected outcome, and the failure is logged as an error with its staged id.")]
    public async Task one_failure_does_not_stop_the_rest()
    {
        // Arrange
        var failing = Item();
        var fine = Item();
        _throwOn.Add(failing.Id);

        // Act
        var results = await Run();

        // Assert
        _commits.Should().ContainSingle().Which.Id.Should().Be(fine.Id);
        results.Single(r => r.StagedSubmissionId == failing.Id).Outcome!.Outcome
            .Should().Be(StagedCommitOutcomeKind.Rejected);
        _mocker.GetMock<ILogger<StagedSubmissionBulkCommitter>>().Verify(
            l => l.Log(LogLevel.Error, It.IsAny<EventId>(), It.IsAny<It.IsAnyType>(), It.IsAny<Exception>(),
                It.IsAny<Func<It.IsAnyType, Exception?, string>>()), Times.Once);
        results.Single(r => r.StagedSubmissionId == fine.Id).Outcome!.Outcome
            .Should().Be(StagedCommitOutcomeKind.Committed);
    }

    [Fact(DisplayName =
        "A first commit refused after its new parent was written still shares that parent: the second item with the same name commits to the written parent id, so no duplicate parent is made.")]
    public async Task refused_first_commit_with_written_parent_is_shared()
    {
        // Arrange
        var created = Guid.NewGuid();
        var first = Item(parent: NewParent("Synthetic Show"));
        var second = Item(parent: NewParent("synthetic show"));
        _rejectedWithParentFor = first.Id;
        _createdParentId = created;

        // Act
        await Run();

        // Assert
        var secondDecision = _commits.Single(c => c.Id == second.Id).Decision;
        secondDecision.ParentId.Should().Be(created);
        secondDecision.NewParentName.Should().BeNull();
    }

    [Fact(DisplayName =
        "A first commit that throws before any parent was written (the committer lets the exception out) reports nothing, so a second item with the same new-parent name creates the parent itself; a throw after the parent was written arrives as a Rejected outcome with the parent id and is shared (StagedSubmissionCommitterRules).")]
    public async Task thrown_commit_before_parent_written_shares_nothing()
    {
        // Arrange
        var first = Item(parent: NewParent("Synthetic Show"));
        var second = Item(parent: NewParent("Synthetic Show"));
        _throwOn.Add(first.Id);

        // Act
        var results = await Run();

        // Assert
        var secondDecision = _commits.Single(c => c.Id == second.Id).Decision;
        secondDecision.ParentId.Should().BeNull();
        secondDecision.NewParentName.Should().Be("Synthetic Show");
        results.Single(r => r.StagedSubmissionId == first.Id).Outcome!.Outcome
            .Should().Be(StagedCommitOutcomeKind.Rejected);
    }

    [Fact(DisplayName =
        "Items that are skipped (not High confidence) do not use up the per-call cap: MaxPerCall committable items after skipped ones are all attempted.")]
    public async Task skipped_items_do_not_consume_the_cap()
    {
        // Arrange
        for (var i = 0; i < 10; i++)
        {
            Item(StagedSubmissionConfidence.Low);
        }

        for (var i = 0; i < StagedSubmissionBulkCommitter.MaxPerCall; i++)
        {
            Item();
        }

        // Act
        var results = await Run();

        // Assert
        _commits.Should().HaveCount(StagedSubmissionBulkCommitter.MaxPerCall);
        results.Count(r => r.Attempted).Should().Be(StagedSubmissionBulkCommitter.MaxPerCall);
        results.Should().NotContain(r => r.SkippedReason == StagedSubmissionBulkCommitter.LeftForNextCall);
    }

    [Fact(DisplayName =
        "The same new-parent name under different parent kinds is not shared: each kind creates its own parent.")]
    public async Task same_name_under_different_kinds_is_not_shared()
    {
        // Arrange
        var podcast = Item(parent: NewParent("Synthetic Show"));
        var tv = Item(parent: NewParent("Synthetic Show", StagedSubmissionParentKind.TvShow));
        _parentCreatedFor = podcast.Id;
        _createdParentId = Guid.NewGuid();

        // Act
        await Run();

        // Assert
        var tvDecision = _commits.Single(c => c.Id == tv.Id).Decision;
        tvDecision.ParentId.Should().BeNull();
        tvDecision.NewParentName.Should().Be("Synthetic Show");
    }
}
