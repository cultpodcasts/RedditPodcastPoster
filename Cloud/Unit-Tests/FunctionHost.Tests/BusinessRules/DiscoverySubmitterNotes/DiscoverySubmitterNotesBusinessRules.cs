using System.Net;
using Api.Configuration;
using Api.Dtos;
using Api.Dtos.Extensions;
using Api.Handlers;
using Api.Handlers.Discovery;
using Api.Models;
using Api.Services.Discovery;
using FluentAssertions;
using Microsoft.Extensions.Options;
using Moq;
using Moq.AutoMock;
using RedditPodcastPoster.Models.Discovery;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using RedditPodcastPoster.PushSubscriptions.Configuration;
using Xunit;
using ModelRequest = Api.Models.DiscoverySubmitRequest;

namespace FunctionHost.Tests.BusinessRules.DiscoverySubmitterNotes;

/// <summary>The submitter's notes on a discovery submit (#2215, slice of #2213).</summary>
public class DiscoverySubmitterNotesBusinessRules
{
    private readonly AutoMocker _mocker = new();
    private readonly List<DiscoverySubmission> _stored = [];
    private readonly DiscoveryResultsDocument _report = new(DateTime.UtcNow,
        [new DiscoveryResult { Id = Guid.NewGuid() }, new DiscoveryResult { Id = Guid.NewGuid() }])
    {
        SearchSince = "1.00:00:00",
        State = DiscoveryResultsDocumentState.Unprocessed
    };

    public DiscoverySubmitterNotesBusinessRules()
    {
        _mocker.Use(TimeProvider.System);
        _mocker.Use(Options.Create(new DiscoveryReviewNotificationsOptions()));
        _mocker.GetMock<IDiscoveryResultsService>()
            .Setup(s => s.GetDocuments(It.IsAny<IEnumerable<Guid>>()))
            .ReturnsAsync(() => [_report]);
        _mocker.GetMock<IDiscoveryResultsRepository>()
            .Setup(r => r.TryTransitionState(It.IsAny<Guid>(), It.IsAny<DiscoveryResultsDocumentState>(),
                It.IsAny<DiscoveryResultsDocumentState>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);
        _mocker.GetMock<IDiscoverySubmissionsRepository>()
            .Setup(r => r.Save(It.IsAny<DiscoverySubmission>(), It.IsAny<CancellationToken>()))
            .Callback((DiscoverySubmission s, CancellationToken _) => _stored.Add(s))
            .Returns(Task.CompletedTask);
        _mocker.GetMock<IDiscoverySubmissionsRepository>()
            .Setup(r => r.GetBySubmitter(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns((string subject, CancellationToken _) =>
                _stored.Where(x => x.SubmitterSubject == subject).ToAsyncEnumerable());
    }

    private Guid ResultId => _report.DiscoveryResults.First().Id;

    private ModelRequest Request(
        IReadOnlyList<DiscoverySubmitterItemRequest?>? items = null, string? note = null, string? key = null) => new()
    {
        DiscoveryResultsDocumentIds = [_report.Id],
        ResultIds = [ResultId],
        SubmitterItems = items,
        SubmissionNote = note,
        IdempotencyKey = key
    };

    private Task<DiscoverySubmissionHoldResult> Hold(ModelRequest request, string submitter = "bot") =>
        _mocker.CreateInstance<DiscoverySubmissionHoldService>()
            .HoldAsync(request, submitter, [], CancellationToken.None);

    [Fact(DisplayName = "A supervised submit keeps the submission note and each item's notes, trimmed, on the submission.")]
    public async Task hold_stores_notes()
    {
        // Arrange
        var item = new DiscoverySubmitterItemRequest
        {
            ResultId = ResultId,
            Confidence = "Borderline",
            Note = " why ",
            LanguageCode = "es",
            LanguageNote = "spoken Spanish",
            NonCanonicalSubjects = [" A group ", "a group"],
            SuggestedSearchTerms = ["a term"],
            FlaggedWrongSubjects = [new DiscoveryFlaggedSubjectRequest { Subject = "House of Yahweh", Reason = "hoy" }]
        };

        // Act
        var result = await Hold(Request([item], " round note "));

        // Assert
        result.Status.Should().Be(DiscoverySubmissionHoldStatus.Held);
        var stored = _stored.Should().ContainSingle().Subject;
        stored.SubmissionNote.Should().Be("round note");
        var kept = stored.SubmitterItems.Should().ContainSingle().Subject;
        kept.Confidence.Should().Be("borderline");
        kept.Note.Should().Be("why");
        kept.LanguageCode.Should().Be("es");
        kept.LanguageNote.Should().Be("spoken Spanish");
        kept.NonCanonicalSubjects.Should().Equal("A group");
        kept.SuggestedSearchTerms.Should().Equal("a term");
        kept.FlaggedWrongSubjects.Should().ContainSingle().Which.Subject.Should().Be("House of Yahweh");
    }

    [Theory(DisplayName = "Notes outside the limits refuse the whole submit and hold nothing.")]
    [InlineData("confidence")]
    [InlineData("note")]
    [InlineData("submissionNote")]
    [InlineData("searchTerms")]
    [InlineData("unknownResult")]
    public async Task invalid_notes_are_refused(string problem)
    {
        // Arrange
        var item = new DiscoverySubmitterItemRequest
        {
            ResultId = problem == "unknownResult" ? Guid.NewGuid() : ResultId,
            Confidence = problem == "confidence" ? "sure" : null,
            Note = problem == "note" ? new string('n', DiscoverySubmitterNotesRules.MaxNoteLength + 1) : null,
            SuggestedSearchTerms = problem == "searchTerms"
                ? Enumerable.Range(0, DiscoverySubmitterNotesRules.MaxSearchTerms + 1).Select(x => $"term {x}").ToArray()
                : null
        };
        var note = problem == "submissionNote"
            ? new string('n', DiscoverySubmitterNotesRules.MaxSubmissionNoteLength + 1)
            : null;

        // Act
        var result = await Hold(Request([item], note));

        // Assert
        result.Status.Should().Be(DiscoverySubmissionHoldStatus.InvalidSubmitterNotes);
        result.SubmitterNoteErrors.Should().ContainSingle();
        _stored.Should().BeEmpty();
    }

    [Fact(DisplayName = "A repeat with the same idempotency key returns the first submission, even though its reports are now held.")]
    public async Task repeat_returns_existing_submission()
    {
        // Arrange
        var first = await Hold(Request(key: "round-1"));
        _report.State = DiscoveryResultsDocumentState.PendingSupervisor;

        // Act
        var repeat = await Hold(Request(key: "round-1"));

        // Assert
        repeat.Status.Should().Be(DiscoverySubmissionHoldStatus.Held);
        repeat.SubmissionId.Should().Be(first.SubmissionId);
        _stored.Should().ContainSingle();
    }

    [Fact(DisplayName = "A released submission does not block a new hold under the same idempotency key.")]
    public async Task released_submission_does_not_block_key()
    {
        // Arrange
        var first = await Hold(Request(key: "round-1"));
        _stored.Single().Status = DiscoverySubmissionStatus.Released;

        // Act
        var again = await Hold(Request(key: "round-1"));

        // Assert
        again.Status.Should().Be(DiscoverySubmissionHoldStatus.Held);
        again.SubmissionId.Should().NotBe(first.SubmissionId!.Value);
        _stored.Should().HaveCount(2);
    }

    [Fact(DisplayName = "An idempotency key reused for a different set of reports is refused and holds nothing.")]
    public async Task key_reused_for_other_reports_is_refused()
    {
        // Arrange
        var first = await Hold(Request(key: "round-1"));
        var request = Request(key: "round-1");
        request.DiscoveryResultsDocumentIds = [_report.Id, Guid.NewGuid()];

        // Act
        var result = await Hold(request);

        // Assert
        result.Status.Should().Be(DiscoverySubmissionHoldStatus.IdempotencyKeyReused);
        result.ExistingSubmissionIds.Should().Equal(first.SubmissionId!.Value);
        _stored.Should().ContainSingle();
    }

    [Theory(DisplayName = "A submit over held reports is refused, naming only the caller's own submissions over them.")]
    [InlineData("bot", true)]
    [InlineData("someone else", false)]
    public async Task conflict_names_own_submission(string caller, bool named)
    {
        // Arrange
        var first = await Hold(Request(key: "round-1"));
        _report.State = DiscoveryResultsDocumentState.PendingSupervisor;

        // Act
        var result = await Hold(Request(key: "round-2"), caller);

        // Assert
        result.Status.Should().Be(DiscoverySubmissionHoldStatus.Conflict);
        result.ExistingSubmissionIds.Should().BeEquivalentTo(named ? new[] { first.SubmissionId!.Value } : []);
    }

    [Theory(DisplayName = "An unsupervised submit carrying notes or a retry key is refused and nothing is applied.")]
    [InlineData("note")]
    [InlineData("items")]
    [InlineData("key")]
    public async Task unsupervised_notes_are_refused(string carried)
    {
        // Arrange
        var request = carried switch
        {
            "note" => Request(note: "a note"),
            "items" => Request([new DiscoverySubmitterItemRequest { ResultId = ResultId }]),
            _ => Request(key: "round-1")
        };
        var context = _mocker.GetMock<IHandlerContext>();

        // Act
        await _mocker.CreateInstance<PostDiscoveryCurationHandler>()
            .Handle(context.Object, request, CancellationToken.None);

        // Assert
        context.Verify(x => x.Json(HttpStatusCode.Forbidden, It.IsAny<object>(), It.IsAny<CancellationToken>()),
            Times.Once);
        _mocker.GetMock<IDiscoveryCurationSubmitService>().Verify(
            x => x.SubmitAsync(It.IsAny<ModelRequest>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact(DisplayName = "The submission detail returns the notes against their result, apart from supervisor comments.")]
    public async Task detail_returns_notes()
    {
        // Arrange
        await Hold(Request([new DiscoverySubmitterItemRequest { ResultId = ResultId, Note = "why" }], "round note"));
        var detail = new DiscoverySubmissionDetail(_stored.Single(), [_report], new Dictionary<Guid, DiscoveryPodcastInfo>(),
            true);

        // Act
        var dto = detail.ToDto();

        // Assert
        dto.SubmissionNote.Should().Be("round note");
        dto.ItemComments.Should().BeEmpty();
        var results = dto.Reports.Single().Results.ToArray();
        results.Single(x => x.Id == ResultId).Submitter!.Note.Should().Be("why");
        results.Single(x => x.Id != ResultId).Submitter.Should().BeNull();
    }

    [Fact(DisplayName = "A discovery card's matching podcast carries its default subject and language.")]
    public void matching_podcast_carries_default_subject_and_language()
    {
        // Arrange
        var podcastId = Guid.NewGuid();
        var result = new DiscoveryResult { Id = Guid.NewGuid(), MatchingPodcastIds = [podcastId] };
        var info = new Dictionary<Guid, DiscoveryPodcastInfo>
        {
            [podcastId] = new("Podcast", true, 1, DefaultSubject: "Scientology", Language: "es")
        };

        // Act
        var card = new DiscoveryCurationData([], [result], info, 0, []).ToDto().Results.Single();

        // Assert
        var match = card.MatchingPodcasts.Should().ContainSingle().Subject;
        match.DefaultSubject.Should().Be("Scientology");
        match.Language.Should().Be("es");
    }
}
