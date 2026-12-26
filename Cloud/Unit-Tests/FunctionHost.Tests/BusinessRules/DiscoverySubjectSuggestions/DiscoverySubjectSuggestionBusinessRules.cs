using System.Net;
using AutoFixture;
using FluentAssertions;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Azure.Functions.Worker.Http;
using Microsoft.Extensions.Options;
using Moq;
using Moq.AutoMock;
using Api.Configuration;
using Api.Dtos.Extensions;
using Api.Factories;
using Api.Handlers;
using Api.Handlers.DiscoverySubmissions;
using Api.Models;
using Api.Services.Discovery;
using Azure.Diagnostics;
using RedditPodcastPoster.Auth0.Models;
using RedditPodcastPoster.Models.Discovery;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using RedditPodcastPoster.PushSubscriptions.Configuration;
using FunctionHost.Tests.Api;
using Xunit;

namespace FunctionHost.Tests.BusinessRules.DiscoverySubjectSuggestions;

/// <summary>Business rules for advisory discovery subject suggestions (#1995 / #1984).</summary>
public class DiscoverySubjectSuggestionBusinessRules
{
    private readonly Fixture _fixture = new();
    private readonly AutoMocker _mocker = new();
    private readonly List<DiscoverySubmission> _saved = [];
    private readonly List<DiscoverySubmission> _replaced = [];
    private DiscoverySubmission? _stored;
    private int _refuseReplaceCount;
    private IReadOnlyList<DiscoveryResultsDocument> _documents = [];

    public DiscoverySubjectSuggestionBusinessRules()
    {
        _mocker.Use(TimeProvider.System);
        _mocker.Use(Options.Create(new DiscoveryReviewNotificationsOptions()));
        _mocker.GetMock<IDiscoveryResultsService>()
            .Setup(s => s.GetDocuments(It.IsAny<IEnumerable<Guid>>()))
            .ReturnsAsync(() => _documents);
        _mocker.GetMock<IDiscoveryResultsRepository>()
            .Setup(r => r.TryTransitionState(It.IsAny<Guid>(), It.IsAny<DiscoveryResultsDocumentState>(),
                It.IsAny<DiscoveryResultsDocumentState>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);
        _mocker.GetMock<IDiscoverySubmissionsRepository>()
            .Setup(r => r.Save(It.IsAny<DiscoverySubmission>(), It.IsAny<CancellationToken>()))
            .Callback((DiscoverySubmission s, CancellationToken _) => _saved.Add(s))
            .Returns(Task.CompletedTask);
        _mocker.GetMock<IDiscoverySubmissionsRepository>()
            .Setup(r => r.GetById(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            // A fresh copy per read, as Cosmos returns, so a refused write does not leave the mutation behind.
            .ReturnsAsync(() => _stored == null ? null : System.Text.Json.JsonSerializer.Deserialize<DiscoverySubmission>(System.Text.Json.JsonSerializer.Serialize(_stored)));
        _mocker.GetMock<IDiscoverySubmissionsRepository>()
            .Setup(r => r.TryReplace(It.IsAny<DiscoverySubmission>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((DiscoverySubmission s, string _, CancellationToken _) =>
            {
                if (_refuseReplaceCount > 0)
                {
                    _refuseReplaceCount--;
                    return null;
                }

                _replaced.Add(s);
                return "etag-new";
            });
    }

    [Fact(DisplayName =
        "A supervised submit stores each subject suggestion (subject, reason, matchedTerms) against its result id with a server-assigned id, because the supervisor sees them on the held submission.")]
    public async Task hold_stores_suggestions()
    {
        // Arrange
        var report = Report(2);
        _documents = [report];
        var resultId = report.DiscoveryResults.First().Id;
        var sut = _mocker.CreateInstance<DiscoverySubmissionHoldService>();

        // Act
        var result = await sut.HoldAsync(
            Request(report, [new DiscoverySubjectSuggestionInput(resultId, " Flat Earth ", " Show is about it ", ["flat earth", "Flat Earth", "globe"])]),
            "bot", [], CancellationToken.None);

        // Assert
        result.Status.Should().Be(DiscoverySubmissionHoldStatus.Held);
        var stored = _saved.Should().ContainSingle().Subject.SubjectSuggestions.Should().ContainSingle().Subject;
        stored.Id.Should().NotBe(Guid.Empty);
        stored.ResultId.Should().Be(resultId);
        stored.Subject.Should().Be("Flat Earth");
        stored.Reason.Should().Be("Show is about it");
        stored.MatchedTerms.Should().Equal("flat earth", "globe");
    }

    [Fact(DisplayName =
        "A supervised submit with no subject suggestions stores none (null), because suggestions are optional.")]
    public async Task hold_without_suggestions_stores_none()
    {
        // Arrange
        var report = Report(1);
        _documents = [report];
        var sut = _mocker.CreateInstance<DiscoverySubmissionHoldService>();

        // Act
        await sut.HoldAsync(Request(report, null), "bot", [], CancellationToken.None);

        // Assert
        _saved.Should().ContainSingle().Which.SubjectSuggestions.Should().BeNull();
    }

    [Fact(DisplayName =
        "A supervised submit with an invalid subject suggestion is refused with InvalidSubjectSuggestions, nothing is saved and no report is moved, because the agent must learn its input was wrong.")]
    public async Task invalid_suggestion_refuses_hold()
    {
        // Arrange
        var report = Report(1);
        _documents = [report];
        var sut = _mocker.CreateInstance<DiscoverySubmissionHoldService>();

        // Act
        var result = await sut.HoldAsync(
            Request(report, [new DiscoverySubjectSuggestionInput(report.DiscoveryResults.First().Id, "", "why", [])]),
            "bot", [], CancellationToken.None);

        // Assert
        result.Status.Should().Be(DiscoverySubmissionHoldStatus.InvalidSubjectSuggestions);
        result.SubjectSuggestionErrors.Should().NotBeEmpty();
        _saved.Should().BeEmpty();
        _mocker.GetMock<IDiscoveryResultsRepository>().Verify(r => r.TryTransitionState(It.IsAny<Guid>(),
            It.IsAny<DiscoveryResultsDocumentState>(), It.IsAny<DiscoveryResultsDocumentState>(),
            It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact(DisplayName =
        "A subject suggestion for a result id that is not in the submitted reports is invalid, because a suggestion must belong to a held result.")]
    public void unknown_result_is_invalid()
    {
        // Arrange
        var known = new HashSet<Guid> { Guid.NewGuid() };

        // Act
        var errors = DiscoverySubjectSuggestionRules.Validate(
            [new DiscoverySubjectSuggestionInput(Guid.NewGuid(), "s", "r", [])], known);

        // Assert
        errors.Should().ContainSingle().Which.Should().Contain("resultId");
    }

    [Theory(DisplayName =
        "A subject suggestion with a blank subject, blank reason, null matchedTerms or a blank matched term is invalid, because each carries information the supervisor needs.")]
    [InlineData(null, "r", "t")]
    [InlineData("  ", "r", "t")]
    [InlineData("s", null, "t")]
    [InlineData("s", "  ", "t")]
    [InlineData("s", "r", " ")]
    public void blank_fields_are_invalid(string? subject, string? reason, string term)
    {
        // Arrange
        var id = Guid.NewGuid();

        // Act
        var errors = DiscoverySubjectSuggestionRules.Validate(
            [new DiscoverySubjectSuggestionInput(id, subject, reason, [term])], new HashSet<Guid> { id });

        // Assert
        errors.Should().NotBeEmpty();
    }

    [Fact(DisplayName = "A subject suggestion with null matchedTerms is invalid, while an empty array is valid.")]
    public void matched_terms_must_be_an_array()
    {
        // Arrange
        var id = Guid.NewGuid();
        var known = new HashSet<Guid> { id };

        // Act
        var nullTerms = DiscoverySubjectSuggestionRules.Validate([new DiscoverySubjectSuggestionInput(id, "s", "r", null)], known);
        var emptyTerms = DiscoverySubjectSuggestionRules.Validate([new DiscoverySubjectSuggestionInput(id, "s", "r", [])], known);

        // Assert
        nullTerms.Should().NotBeEmpty();
        emptyTerms.Should().BeEmpty();
    }

    [Theory(DisplayName =
        "Subject suggestions enforce the length and count caps (subject 200, reason 1000, 20 terms of 200, 10 per result, 100 per submission): at the cap is valid, over it is invalid.")]
    [InlineData(200, 1000, 20, 200, true)]
    [InlineData(201, 1000, 20, 200, false)]
    [InlineData(200, 1001, 20, 200, false)]
    [InlineData(200, 1000, 21, 200, false)]
    [InlineData(200, 1000, 20, 201, false)]
    public void length_caps(int subjectLength, int reasonLength, int termCount, int termLength, bool valid)
    {
        // Arrange
        var id = Guid.NewGuid();
        var terms = Enumerable.Range(0, termCount).Select(i => i.ToString().PadRight(termLength, 'x')).ToArray();

        // Act
        var errors = DiscoverySubjectSuggestionRules.Validate(
            [new DiscoverySubjectSuggestionInput(id, new string('s', subjectLength), new string('r', reasonLength), terms)],
            new HashSet<Guid> { id });

        // Assert
        (errors.Count == 0).Should().Be(valid);
    }

    [Fact(DisplayName =
        "More than 10 suggestions for one result, more than 100 in a submission, or the same subject twice for one result are invalid.")]
    public void count_caps_and_duplicates()
    {
        // Arrange
        var ids = Enumerable.Range(0, 11).Select(_ => Guid.NewGuid()).ToArray();
        var known = ids.ToHashSet();
        DiscoverySubjectSuggestionInput Make(Guid id, int n) => new(id, $"subject {n}", "r", []);

        // Act
        var tenOnOne = DiscoverySubjectSuggestionRules.Validate(
            Enumerable.Range(0, DiscoverySubjectSuggestionRules.MaxSuggestionsPerResult).Select(n => Make(ids[0], n)).ToArray(), known);
        var elevenOnOne = DiscoverySubjectSuggestionRules.Validate(
            Enumerable.Range(0, DiscoverySubjectSuggestionRules.MaxSuggestionsPerResult + 1).Select(n => Make(ids[0], n)).ToArray(), known);
        var hundredAcross = DiscoverySubjectSuggestionRules.Validate(
            Enumerable.Range(0, 100).Select(n => Make(ids[n % 11], n)).ToArray(), known);
        var overHundred = DiscoverySubjectSuggestionRules.Validate(
            Enumerable.Range(0, 101).Select(n => Make(ids[n % 11], n)).ToArray(), known);
        var duplicate = DiscoverySubjectSuggestionRules.Validate(
            [new DiscoverySubjectSuggestionInput(ids[0], "Moon", "r", []), new DiscoverySubjectSuggestionInput(ids[0], " moon ", "r", [])], known);

        // Assert
        tenOnOne.Should().BeEmpty();
        elevenOnOne.Should().NotBeEmpty();
        hundredAcross.Should().BeEmpty();
        overHundred.Should().NotBeEmpty();
        duplicate.Should().NotBeEmpty();
    }

    [Fact(DisplayName =
        "Removing a subject suggestion removes only that one, keeps the others and the accepted set, and records a history entry, because the curator may drop a suggestion without touching anything else.")]
    public async Task remove_removes_only_that_suggestion()
    {
        // Arrange
        var keep = Suggestion();
        var drop = Suggestion();
        _stored = Submission(keep, drop);
        var accepted = _stored.SubmitterAcceptedResultIds;
        var sut = _mocker.CreateInstance<DiscoverySubmissionReviewService>();

        // Act
        var result = await sut.RemoveSubjectSuggestion(_stored.Id, drop.Id, Supervisor(), CancellationToken.None);

        // Assert
        result.Status.Should().Be(DiscoverySubmissionCommandStatus.Ok);
        var written = _replaced.Should().ContainSingle().Subject;
        written.SubjectSuggestions.Should().ContainSingle().Which.Id.Should().Be(keep.Id);
        written.SubmitterAcceptedResultIds.Should().Equal(accepted);
        written.SupervisorAcceptedResultIds.Should().BeNull();
        written.History.Last().Action.Should().Be(DiscoverySubmissionReviewService.SubjectSuggestionRemovedAction);
    }

    [Fact(DisplayName =
        "Removing the last subject suggestion clears the field (null).")]
    public async Task remove_last_clears_field()
    {
        // Arrange
        var only = Suggestion();
        _stored = Submission(only);
        var sut = _mocker.CreateInstance<DiscoverySubmissionReviewService>();

        // Act
        await sut.RemoveSubjectSuggestion(_stored.Id, only.Id, Supervisor(), CancellationToken.None);

        // Assert
        _replaced.Should().ContainSingle().Which.SubjectSuggestions.Should().BeNull();
    }

    [Fact(DisplayName =
        "Removing a subject suggestion that is already gone succeeds without writing, because the command is idempotent.")]
    public async Task remove_is_idempotent()
    {
        // Arrange
        _stored = Submission(Suggestion());
        var sut = _mocker.CreateInstance<DiscoverySubmissionReviewService>();

        // Act
        var result = await sut.RemoveSubjectSuggestion(_stored.Id, Guid.NewGuid(), Supervisor(), CancellationToken.None);

        // Assert
        result.Status.Should().Be(DiscoverySubmissionCommandStatus.Ok);
        _replaced.Should().BeEmpty();
    }

    [Fact(DisplayName = "Removing a subject suggestion from an unknown submission is NotFound.")]
    public async Task remove_unknown_submission_is_not_found()
    {
        // Arrange
        _stored = null;
        var sut = _mocker.CreateInstance<DiscoverySubmissionReviewService>();

        // Act
        var result = await sut.RemoveSubjectSuggestion(Guid.NewGuid(), Guid.NewGuid(), Supervisor(), CancellationToken.None);

        // Assert
        result.Status.Should().Be(DiscoverySubmissionCommandStatus.NotFound);
    }

    [Fact(DisplayName =
        "Removing a subject suggestion is a Conflict once the submission is no longer reviewable (applied), because nothing can change after ingest.")]
    public async Task remove_after_apply_is_conflict()
    {
        // Arrange
        var s = Suggestion();
        _stored = Submission(s);
        _stored.Status = DiscoverySubmissionStatus.Applied;
        var sut = _mocker.CreateInstance<DiscoverySubmissionReviewService>();

        // Act
        var result = await sut.RemoveSubjectSuggestion(_stored.Id, s.Id, Supervisor(), CancellationToken.None);

        // Assert
        result.Status.Should().Be(DiscoverySubmissionCommandStatus.Conflict);
        _replaced.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "Removing a subject suggestion by a caller who may not review the submission is Forbidden.")]
    public async Task remove_by_non_reviewer_is_forbidden()
    {
        // Arrange
        var s = Suggestion();
        _stored = Submission(s);
        var sut = _mocker.CreateInstance<DiscoverySubmissionReviewService>();

        // Act
        var result = await sut.RemoveSubjectSuggestion(_stored.Id, s.Id,
            new SupervisionCaller("someone", false, false), CancellationToken.None);

        // Assert
        result.Status.Should().Be(DiscoverySubmissionCommandStatus.Forbidden);
        _replaced.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "Removing a subject suggestion retries after a concurrent write (412) and still removes it, because removal does not depend on the client's etag.")]
    public async Task remove_retries_on_etag_conflict()
    {
        // Arrange
        var s = Suggestion();
        _stored = Submission(s);
        _refuseReplaceCount = 1;
        var sut = _mocker.CreateInstance<DiscoverySubmissionReviewService>();

        // Act
        var result = await sut.RemoveSubjectSuggestion(_stored.Id, s.Id, Supervisor(), CancellationToken.None);

        // Assert
        result.Status.Should().Be(DiscoverySubmissionCommandStatus.Ok);
        _replaced.Should().ContainSingle();
    }

    [Fact(DisplayName =
        "The remove-suggestion command answers an empty 202 (never a body) on success, 404 for an unknown submission and 409 for a non-reviewable one, because commands acknowledge and the client re-reads the submission.")]
    public async Task handler_status_mapping()
    {
        // Arrange
        var service = _mocker.GetMock<IDiscoverySubmissionReviewService>();
        var ctx = _mocker.GetMock<IHandlerContext>();
        var response = _mocker.GetMock<HttpResponseData>().Object;
        ctx.Setup(c => c.Subject).Returns("sup");
        ctx.Setup(c => c.HasScope("supervise")).Returns(true);
        ctx.Setup(c => c.Accepted()).Returns(response);
        ctx.Setup(c => c.NotFound(It.IsAny<object>(), It.IsAny<CancellationToken>())).ReturnsAsync(response);
        ctx.Setup(c => c.Conflict(It.IsAny<object>(), It.IsAny<CancellationToken>())).ReturnsAsync(response);
        var route = new DiscoverySubjectSuggestionRoute(Guid.NewGuid(), Guid.NewGuid());
        var sut = _mocker.CreateInstance<DeleteDiscoverySubjectSuggestionHandler>();

        // Act
        service.Setup(s => s.RemoveSubjectSuggestion(route.SubmissionId, route.SuggestionId, It.IsAny<SupervisionCaller>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new DiscoverySubmissionCommandResult(DiscoverySubmissionCommandStatus.Ok));
        await sut.Handle(ctx.Object, route, CancellationToken.None);
        service.Setup(s => s.RemoveSubjectSuggestion(route.SubmissionId, route.SuggestionId, It.IsAny<SupervisionCaller>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new DiscoverySubmissionCommandResult(DiscoverySubmissionCommandStatus.NotFound));
        await sut.Handle(ctx.Object, route, CancellationToken.None);
        service.Setup(s => s.RemoveSubjectSuggestion(route.SubmissionId, route.SuggestionId, It.IsAny<SupervisionCaller>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new DiscoverySubmissionCommandResult(DiscoverySubmissionCommandStatus.Conflict, "x"));
        await sut.Handle(ctx.Object, route, CancellationToken.None);

        // Assert
        ctx.Verify(c => c.Accepted(), Times.Once);
        ctx.Verify(c => c.Accepted(It.IsAny<object>(), It.IsAny<CancellationToken>()), Times.Never);
        ctx.Verify(c => c.NotFound(It.IsAny<object>(), It.IsAny<CancellationToken>()), Times.Once);
        ctx.Verify(c => c.Conflict(It.IsAny<object>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Theory(DisplayName =
        "The remove-suggestion route admits only supervise or admin callers (not curate or curate:supervised), because the supervised bot must not edit its own review.")]
    [InlineData("curate:supervised", false)]
    [InlineData("curate", false)]
    [InlineData("supervise", true)]
    [InlineData("admin", true)]
    public async Task route_permissions(string permission, bool admitted)
    {
        // Arrange
        _mocker.Use(Options.Create(new HostingOptions { TestMode = false, UserRoles = [] }));
        _mocker.GetMock<IClientPrincipalFactory>()
            .Setup(f => f.CreateAsync(It.IsAny<HttpRequestData>()))
            .ReturnsAsync(new ClientPrincipal
            {
                Claims = [new ClientPrincipalClaim { Type = "permissions", Value = permission }]
            });
        _mocker.GetMock<IMemoryProbeOrchestrator>()
            .Setup(m => m.Start(It.IsAny<string>()))
            .Returns(Mock.Of<IMemoryProbeScope>());
        _mocker.GetMock<IDeleteDiscoverySubjectSuggestionHandler>()
            .Setup(h => h.Handle(It.IsAny<IHandlerContext>(), It.IsAny<DiscoverySubjectSuggestionRoute>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((IHandlerContext ctx, DiscoverySubjectSuggestionRoute _, CancellationToken _) => ctx.Accepted());
        var sut = _mocker.CreateInstance<global::Api.Controllers.DiscoverySubmissionsController>();
        var (req, _) = HttpTestHelpers.CreateRequestResponse("DELETE");

        // Act
        var result = await sut.DeleteSubjectSuggestion(req.Object, Guid.NewGuid(), Guid.NewGuid(), null!, CancellationToken.None);

        // Assert
        result.StatusCode.Should().Be(admitted ? HttpStatusCode.Accepted : HttpStatusCode.Unauthorized);
    }

    [Fact(DisplayName =
        "INVARIANT: Subject suggestions are advisory only: holding them and rendering the submission detail leave every result's subjects and subjectMatches unchanged and never reach the subject matcher, because the curator decides.")]
    public async Task suggestions_are_not_applied_to_subjects()
    {
        // Arrange
        var report = Report(1);
        var result = report.DiscoveryResults.First();
        result.Subjects = ["Existing"];
        result.SubjectMatches = [];
        _documents = [report];
        var sut = _mocker.CreateInstance<DiscoverySubmissionHoldService>();

        // Act
        await sut.HoldAsync(Request(report, [new DiscoverySubjectSuggestionInput(result.Id, "Suggested", "r", ["t"])]),
            "bot", [], CancellationToken.None);
        var detail = new DiscoverySubmissionDetail(_saved.Single(), [report], new Dictionary<Guid, DiscoveryPodcastInfo>(), true)
            .ToDto();

        // Assert
        result.Subjects.Should().Equal("Existing");
        result.SubjectMatches.Should().BeEmpty();
        var item = detail.Reports.Single().Results.Single();
        item.Subjects.Should().Equal("Existing");
        item.SubjectMatches.Should().BeEmpty();
        item.SubjectSuggestions.Should().ContainSingle().Which.Subject.Should().Be("Suggested");
    }

    [Fact(DisplayName =
        "A result with no suggestions has SubjectSuggestions null on the detail item (omitted from JSON), so existing readers are unaffected.")]
    public void item_without_suggestions_omits_field()
    {
        // Arrange
        var report = Report(1);
        var submission = Submission();
        submission.SubjectSuggestions = null;

        // Act
        var detail = new DiscoverySubmissionDetail(submission, [report], new Dictionary<Guid, DiscoveryPodcastInfo>(), true).ToDto();

        // Assert
        detail.Reports.Single().Results.Single().SubjectSuggestions.Should().BeNull();
        System.Text.Json.JsonSerializer.Serialize(detail.Reports.Single().Results.Single())
            .Should().NotContain("subjectSuggestions");
    }

    private DiscoverySubjectSuggestion Suggestion() => new()
    {
        Id = Guid.NewGuid(), ResultId = Guid.NewGuid(), Subject = "s", Reason = "r", MatchedTerms = ["t"]
    };

    private DiscoverySubmission Submission(params DiscoverySubjectSuggestion[] suggestions) => new()
    {
        Id = Guid.NewGuid(),
        Status = DiscoverySubmissionStatus.Pending,
        SubmitterSubject = "bot",
        ETag = "etag-1",
        SubmitterAcceptedResultIds = [Guid.NewGuid()],
        SubjectSuggestions = suggestions.Length > 0 ? suggestions : null
    };

    private static SupervisionCaller Supervisor() => new("supervisor", false, true);

    private DiscoveryResultsDocument Report(int results) =>
        new(DateTime.UtcNow.AddDays(-1),
            Enumerable.Range(0, results).Select(_ => new DiscoveryResult { Id = _fixture.Create<Guid>() }).ToList())
        {
            SearchSince = _fixture.Create<string>()
        };

    private static DiscoverySubmitRequest Request(DiscoveryResultsDocument report,
        IReadOnlyList<DiscoverySubjectSuggestionInput>? suggestions) =>
        new()
        {
            DiscoveryResultsDocumentIds = [report.Id],
            ResultIds = [report.DiscoveryResults.First().Id],
            SubjectSuggestions = suggestions
        };

    [Fact(DisplayName = "A null suggestion entry is reported as required, not an unhandled error.")]
    public void a_null_entry_is_reported()
    {
        // Arrange
        var request = new global::Api.Dtos.DiscoverySubmitRequest { SubjectSuggestions = [null!] };

        // Act
        var errors = DiscoverySubjectSuggestionRules.Validate(
            global::Api.Dtos.Extensions.RequestModelExtensions.ToModel(request).SubjectSuggestions,
            new HashSet<Guid>());

        // Assert
        errors.Should().ContainSingle().Which.Should().Be("subjectSuggestions[0]: entry is required.");
    }
}
