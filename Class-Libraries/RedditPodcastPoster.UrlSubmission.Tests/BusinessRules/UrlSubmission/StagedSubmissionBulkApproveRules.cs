using FluentAssertions;
using Microsoft.Extensions.Options;
using Moq;
using Moq.AutoMock;
using RedditPodcastPoster.Models.ContentKinds;
using RedditPodcastPoster.Models.StagedSubmissions;
using RedditPodcastPoster.PodcastServices.Abstractions.Models;
using RedditPodcastPoster.UrlSubmission.Staging;
using Xunit;

namespace RedditPodcastPoster.UrlSubmission.Tests.BusinessRules.UrlSubmission;

/// <summary>
/// Supervisor bulk approve (#1802, slice B of #1686). The bulk path only loops over the single-item
/// <see cref="IStagedSubmissionCommitter.ApproveSupervisorReview"/>; every state, ETag and permission rule stays in
/// that one place. All ids, ETags and URLs are synthetic.
/// </summary>
public class StagedSubmissionBulkApproveRules
{
    private readonly AutoMocker _mocker = new();
    private readonly List<(Guid Id, string? ETag, string Approver)> _approvals = [];
    private readonly Dictionary<Guid, StagedCommitOutcome> _outcomes = [];
    private readonly HashSet<Guid> _throwOn = [];
    private readonly ManualClock _clock = new();
    private TimeSpan _eachItemTakes = TimeSpan.Zero;
    private int _budgetSeconds = 150;
    private bool _configured;

    public StagedSubmissionBulkApproveRules()
    {
        _mocker.GetMock<IStagedSubmissionCommitter>()
            .Setup(c => c.ApproveSupervisorReview(It.IsAny<Guid>(), It.IsAny<string?>(), It.IsAny<string>(), It.IsAny<bool>(),
                It.IsAny<IndexingContext>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Guid id, string? etag, string approver, bool _, IndexingContext _, CancellationToken _) =>
            {
                _approvals.Add((id, etag, approver));
                _clock.Advance(_eachItemTakes);
                if (_throwOn.Contains(id))
                {
                    throw new InvalidOperationException("synthetic failure");
                }

                return _outcomes.TryGetValue(id, out var outcome)
                    ? outcome
                    : StagedCommitOutcome.Of(StagedCommitOutcomeKind.Committed);
            });
    }

    [Theory(DisplayName = "A bulk approve applies the admin rule to every item: the caller's admin standing is passed to each approve.")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task bulk_approve_passes_admin_standing(bool isAdmin)
    {
        // Arrange
        var items = new[] { Request(), Request() };
        Configure();

        // Act
        await _mocker.CreateInstance<StagedSubmissionBulkCommitter>()
            .ApproveSupervisorReviews("supervisor|1", isAdmin, items, new IndexingContext(), CancellationToken.None);

        // Assert
        _mocker.GetMock<IStagedSubmissionCommitter>().Verify(x => x.ApproveSupervisorReview(It.IsAny<Guid>(),
            It.IsAny<string?>(), It.IsAny<string>(), isAdmin, It.IsAny<IndexingContext>(),
            It.IsAny<CancellationToken>()), Times.Exactly(items.Length));
    }

    private static StagedBulkApproveRequestItem Request(string? etag = "\"e\"") => new(Guid.NewGuid(), etag);

    private sealed class ManualClock : TimeProvider
    {
        private DateTimeOffset _now = new(2026, 12, 15, 9, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => _now;
        public void Advance(TimeSpan by) => _now += by;
    }

    private Task<IReadOnlyList<StagedBulkApproveItem>> Run(params StagedBulkApproveRequestItem[] items)
    {
        Configure();
        return RunCore(items);
    }

    private void Configure()
    {
        if (_configured)
        {
            return;
        }

        _configured = true;
        _mocker.Use<TimeProvider>(_clock);
        _mocker.Use(Options.Create(new SubmitStagingOptions { BulkApproveBudgetSeconds = _budgetSeconds }));
    }

    private Task<IReadOnlyList<StagedBulkApproveItem>> RunCore(StagedBulkApproveRequestItem[] items) =>
        _mocker.CreateInstance<StagedSubmissionBulkCommitter>()
            .ApproveSupervisorReviews("supervisor|1", false, items, new IndexingContext(), CancellationToken.None);

    [Fact(DisplayName =
        "Each item is approved on its own through the single-item approve, as the calling supervisor, with its own ETag, in request order.")]
    public async Task each_item_is_approved_with_its_own_etag_in_order()
    {
        // Arrange
        var first = Request("\"one\"");
        var second = Request("\"two\"");

        // Act
        var results = await Run(first, second);

        // Assert
        _approvals.Should().Equal(
            (first.Id, "\"one\"", "supervisor|1"),
            (second.Id, "\"two\"", "supervisor|1"));
        results.Select(r => r.StagedSubmissionId).Should().Equal(first.Id, second.Id);
        results.Should().OnlyContain(r => r.Succeeded);
    }

    [Fact(DisplayName =
        "One item that throws is reported as a failed (Rejected) outcome and the other items are still approved, so one bad item never aborts the batch.")]
    public async Task a_throwing_item_does_not_abort_the_batch()
    {
        // Arrange
        var good1 = Request();
        var bad = Request();
        var good2 = Request();
        _throwOn.Add(bad.Id);

        // Act
        var results = await Run(good1, bad, good2);

        // Assert
        results.Should().HaveCount(3);
        results.Single(r => r.StagedSubmissionId == bad.Id).Outcome.Outcome.Should().Be(StagedCommitOutcomeKind.Rejected);
        results.Single(r => r.StagedSubmissionId == bad.Id).Succeeded.Should().BeFalse();
        results.Single(r => r.StagedSubmissionId == good1.Id).Succeeded.Should().BeTrue();
        results.Single(r => r.StagedSubmissionId == good2.Id).Succeeded.Should().BeTrue();
        _approvals.Select(a => a.Id).Should().Equal(good1.Id, bad.Id, good2.Id);
    }

    [Fact(DisplayName =
        "Each item reports its own committer outcome (conflict, not permitted, not found), and only a committed item counts as a success.")]
    public async Task per_item_outcomes_are_carried_and_only_committed_succeeds()
    {
        // Arrange
        var committed = Request();
        var conflict = Request();
        var notPermitted = Request();
        var notFound = Request();
        var notStaged = Request();
        _outcomes[conflict.Id] = StagedCommitOutcome.Of(StagedCommitOutcomeKind.Conflict);
        _outcomes[notPermitted.Id] = StagedCommitOutcome.Of(StagedCommitOutcomeKind.NotPermitted, "synthetic");
        _outcomes[notFound.Id] = StagedCommitOutcome.Of(StagedCommitOutcomeKind.NotFound);
        _outcomes[notStaged.Id] = StagedCommitOutcome.Of(StagedCommitOutcomeKind.NotStaged);

        // Act
        var results = await Run(committed, conflict, notPermitted, notFound, notStaged);

        // Assert
        results.Select(r => r.Outcome.Outcome).Should().Equal(
            StagedCommitOutcomeKind.Committed, StagedCommitOutcomeKind.Conflict, StagedCommitOutcomeKind.NotPermitted,
            StagedCommitOutcomeKind.NotFound, StagedCommitOutcomeKind.NotStaged);
        results.Where(r => r.Succeeded).Select(r => r.StagedSubmissionId).Should().Equal(committed.Id);
        results.Single(r => r.StagedSubmissionId == notPermitted.Id).Outcome.Message.Should().Be("synthetic");
    }

    [Theory(DisplayName =
        "An item with no ETag is never forced: it is reported as a conflict, the single-item approve is not called for it (a null ETag there means no check), and the other items are still approved.")]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task an_item_without_an_etag_is_skipped_not_forced(string? etag)
    {
        // Arrange
        var stale = Request(etag);
        var good = Request();

        // Act
        var results = await Run(stale, good);

        // Assert
        _approvals.Select(a => a.Id).Should().Equal(good.Id);
        results.Single(r => r.StagedSubmissionId == stale.Id).Outcome.Outcome.Should().Be(StagedCommitOutcomeKind.Conflict);
        results.Single(r => r.StagedSubmissionId == stale.Id).Succeeded.Should().BeFalse();
        results.Single(r => r.StagedSubmissionId == good.Id).Succeeded.Should().BeTrue();
    }

    [Fact(DisplayName =
        "A stale item (the committer answers Conflict because its ETag moved on) is skipped and not forced: it is not retried with another ETag and the rest of the batch continues.")]
    public async Task a_stale_item_is_skipped_not_forced()
    {
        // Arrange
        var stale = Request("\"old\"");
        var good = Request();
        _outcomes[stale.Id] = StagedCommitOutcome.Of(StagedCommitOutcomeKind.Conflict);

        // Act
        var results = await Run(stale, good);

        // Assert
        _approvals.Count(a => a.Id == stale.Id).Should().Be(1);
        _approvals.Single(a => a.Id == stale.Id).ETag.Should().Be("\"old\"");
        results.Single(r => r.StagedSubmissionId == stale.Id).Succeeded.Should().BeFalse();
        results.Single(r => r.StagedSubmissionId == good.Id).Succeeded.Should().BeTrue();
    }

    [Fact(DisplayName =
        "A committed item carries the single-item commit's ids and every per-URL outcome through untouched, so each stored URL is reported.")]
    public async Task committed_item_carries_ids_and_per_url_outcomes()
    {
        // Arrange
        var item = Request();
        var parentId = Guid.NewGuid();
        var childId = Guid.NewGuid();
        StagedSubmissionCommitUrl[] urls =
        [
            new() { Url = "https://example.test/apple", Outcome = StagedSubmissionUrlOutcome.Attached },
            new() { Url = "https://example.test/youtube", Outcome = StagedSubmissionUrlOutcome.Conflict, Message = "synthetic" }
        ];
        _outcomes[item.Id] = new StagedCommitOutcome(StagedCommitOutcomeKind.Committed, ContentKind.Episode, parentId,
            childId, ParentCreated: true, Urls: urls);

        // Act
        var results = await Run(item);

        // Assert
        var outcome = results.Single().Outcome;
        outcome.ParentId.Should().Be(parentId);
        outcome.ChildId.Should().Be(childId);
        outcome.ParentCreated.Should().BeTrue();
        outcome.Urls.Should().BeSameAs(urls);
        results.Single().Succeeded.Should().BeTrue();
    }

    [Fact(DisplayName =
        "The same staged id named twice is approved once (the first ETag), so a duplicate entry can never double-approve or re-commit an item.")]
    public async Task a_duplicate_id_is_approved_once()
    {
        // Arrange
        var id = Guid.NewGuid();
        var other = Request();

        // Act
        var results = await Run(new StagedBulkApproveRequestItem(id, "\"first\""),
            new StagedBulkApproveRequestItem(id, "\"second\""), other);

        // Assert
        _approvals.Where(a => a.Id == id).Should().ContainSingle().Which.ETag.Should().Be("\"first\"");
        results.Select(r => r.StagedSubmissionId).Should().Equal(id, other.Id);
    }

    [Fact(DisplayName =
        "A batch of exactly MaxPerCall distinct items is approved in full, but one more is refused before anything is approved, so one call stays bounded.")]
    public async Task the_cap_is_max_per_call_distinct_items()
    {
        // Arrange
        var atCap = Enumerable.Range(0, StagedSubmissionBulkCommitter.MaxPerCall).Select(_ => Request()).ToArray();
        var overCap = atCap.Append(Request()).ToArray();

        // Act
        var full = await Run(atCap);
        var refused = await Record.ExceptionAsync(() => Run(overCap));

        // Assert
        full.Should().HaveCount(StagedSubmissionBulkCommitter.MaxPerCall);
        refused.Should().BeOfType<ArgumentException>();
        _approvals.Should().HaveCount(StagedSubmissionBulkCommitter.MaxPerCall);
    }

    [Fact(DisplayName =
        "A cancelled call stops and propagates the cancellation instead of reporting the remaining items as failed.")]
    public async Task cancellation_propagates()
    {
        // Arrange
        using var cts = new CancellationTokenSource();
        var item = Request();
        _mocker.GetMock<IStagedSubmissionCommitter>()
            .Setup(c => c.ApproveSupervisorReview(It.IsAny<Guid>(), It.IsAny<string?>(), It.IsAny<string>(), It.IsAny<bool>(),
                It.IsAny<IndexingContext>(), It.IsAny<CancellationToken>()))
            .Returns(() =>
            {
                cts.Cancel();
                throw new OperationCanceledException(cts.Token);
            });

        // Act
        Configure();
        var act = () => _mocker.CreateInstance<StagedSubmissionBulkCommitter>()
            .ApproveSupervisorReviews("supervisor|1", false, [item], new IndexingContext(), cts.Token);

        // Assert
        await act.Should().ThrowAsync<OperationCanceledException>();
    }

    [Fact(DisplayName =
        "Once the time budget is spent no further item is started: the rest are reported NotAttempted (not Conflict, not committed), the committer is not called for them, and they can be resent with the same ETag.")]
    public async Task items_after_the_budget_are_not_attempted()
    {
        // Arrange: budget 100 s, each item takes 40 s, so items start at 0, 40 and 80 s and the fourth would start at 120 s.
        _budgetSeconds = 100;
        _eachItemTakes = TimeSpan.FromSeconds(40);
        var items = Enumerable.Range(0, 5).Select(_ => Request()).ToArray();

        // Act
        var results = await Run(items);

        // Assert
        _approvals.Select(a => a.Id).Should().Equal(items.Take(3).Select(i => i.Id));
        results.Should().HaveCount(5);
        results.Take(3).Should().OnlyContain(r => r.Succeeded);
        var left = results.Skip(3).ToArray();
        left.Select(r => r.StagedSubmissionId).Should().Equal(items.Skip(3).Select(i => i.Id));
        left.Should().OnlyContain(r => r.Outcome.Outcome == StagedCommitOutcomeKind.NotAttempted && !r.Succeeded);
        left.Should().OnlyContain(r => r.Outcome.Message == StagedSubmissionBulkCommitter.LeftForNextCallBudget);
    }

    [Fact(DisplayName =
        "The time budget is checked only between items: an item already started is never interrupted and keeps its real outcome even when it runs far past the budget.")]
    public async Task an_in_flight_item_is_never_interrupted()
    {
        // Arrange
        _budgetSeconds = 10;
        _eachItemTakes = TimeSpan.FromSeconds(1000);
        var first = Request();
        var second = Request();

        // Act
        var results = await Run(first, second);

        // Assert
        results[0].Outcome.Outcome.Should().Be(StagedCommitOutcomeKind.Committed);
        results[1].Outcome.Outcome.Should().Be(StagedCommitOutcomeKind.NotAttempted);
        _approvals.Select(a => a.Id).Should().Equal(first.Id);
    }

    [Fact(DisplayName =
        "Even with a budget of zero the first item is always attempted, so every call makes progress and a retry of the rest cannot loop forever.")]
    public async Task the_first_item_always_runs()
    {
        // Arrange
        _budgetSeconds = 0;
        var first = Request();
        var second = Request();

        // Act
        var results = await Run(first, second);

        // Assert
        results[0].Succeeded.Should().BeTrue();
        results[1].Outcome.Outcome.Should().Be(StagedCommitOutcomeKind.NotAttempted);
        _approvals.Select(a => a.Id).Should().Equal(first.Id);
    }
}
