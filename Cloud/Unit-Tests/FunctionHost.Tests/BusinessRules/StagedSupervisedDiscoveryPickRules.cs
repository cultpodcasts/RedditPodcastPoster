using System.Linq.Expressions;
using Api.Models;
using Api.Services.Discovery;
using AutoFixture;
using FluentAssertions;
using FunctionHost.Tests.Api.Services.Discovery;
using Moq;
using Moq.AutoMock;
using RedditPodcastPoster.Discovery.Services;
using RedditPodcastPoster.Models.Discovery;
using RedditPodcastPoster.Models.StagedSubmissions;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using RedditPodcastPoster.PodcastServices.Abstractions.Models;
using RedditPodcastPoster.UrlSubmission.Models;
using RedditPodcastPoster.UrlSubmission.Staging;
using RedditPodcastPoster.UrlSubmission.Submitters;
using Xunit;
using Podcast = RedditPodcastPoster.Models.Podcasts.Podcast;

namespace FunctionHost.Tests.BusinessRules;

/// <summary>#2253: with <c>submitStaging</c> on, a supervised submitter's picks go straight to staging.</summary>
public class StagedSupervisedDiscoveryPickRules
{
    private readonly Fixture _fixture = new();
    private readonly AutoMocker _mocker = new();
    private readonly DiscoveryResult _picked;
    private readonly DiscoveryResult _unpicked;
    private readonly DiscoveryResultsDocument _document;

    public StagedSupervisedDiscoveryPickRules()
    {
        _picked = Card();
        _unpicked = Card();
        _document = new DiscoveryResultsDocument(DateTime.UtcNow, [_picked, _unpicked]) { SearchSince = "1.00:00:00" };
        _mocker.GetMock<IDiscoveryResultsService>()
            .Setup(s => s.GetDocuments(It.IsAny<IEnumerable<Guid>>()))
            .ReturnsAsync([_document]);
        _mocker.GetMock<IDiscoveryResultsService>()
            .Setup(s => s.TryClaimForProcessing(It.IsAny<Guid[]>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([]);
        _mocker.GetMock<IPodcastRepository>()
            .Setup(r => r.GetAllBy(It.IsAny<Expression<Func<Podcast, bool>>>()))
            .Returns(Items(Array.Empty<Podcast>()));
    }

    private DiscoveryResult Card() => new()
    {
        Id = _fixture.Create<Guid>(),
        Urls = new DiscoveryResultUrls
        {
            Spotify = new Uri($"https://open.spotify.com/episode/{_fixture.Create<Guid>():N}")
        }
    };

    private static async IAsyncEnumerable<T> Items<T>(T[] items)
    {
        foreach (var item in items)
        {
            yield return item;
        }

        await Task.CompletedTask;
    }

    private DiscoverySubmitRequest Request(params Guid[] picks) => new()
    {
        DiscoveryResultsDocumentIds = [_document.Id],
        ResultIds = picks,
        StagingSubmitter = new StagedSubmissionSubmitter
        {
            Subject = _fixture.Create<string>(), Permission = "curate:supervised", Supervised = true
        }
    };

    private void StageReturns(StageOutcome outcome) =>
        _mocker.GetMock<IStagedSubmissionService>()
            .Setup(s => s.StageDiscovery(It.IsAny<Guid>(), It.IsAny<IReadOnlyList<Uri>>(),
                It.IsAny<StagedSubmissionSubmitter>(), It.IsAny<IndexingContext>(), It.IsAny<SubmitOptions>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(outcome);

    private Task<DiscoveryCurationSubmitResult> Stage(DiscoverySubmitRequest request) =>
        _mocker.CreateDiscoveryCurationSubmitService(staging: true)
            .StageSupervisedAsync(request, CancellationToken.None);

    [Fact(DisplayName =
        "A supervised pick is staged only (never ingested), with its note, and only the picks are staged: the other cards stay open.")]
    public async Task pick_is_staged_with_its_note()
    {
        // Arrange
        var stagedId = _fixture.Create<Guid>();
        StageReturns(StageOutcome.Staged(stagedId));
        var note = _fixture.Create<string>();
        var request = Request(_picked.Id);
        request.SubmitterItems = [new() { ResultId = _picked.Id, Note = note }];

        // Act
        var result = await Stage(request);

        // Assert
        result.Outcome!.Results.Should().ContainSingle().Which.StagedSubmissionId.Should().Be(stagedId);
        _mocker.GetMock<IStagedSubmissionService>().Verify(s => s.StageDiscovery(
            _picked.Id, It.IsAny<IReadOnlyList<Uri>>(), request.StagingSubmitter!, It.IsAny<IndexingContext>(),
            It.Is<SubmitOptions>(o => o.StageOnly && o.SubmitterNotes!.Item!.Note == note),
            It.IsAny<CancellationToken>()), Times.Once);
        _mocker.GetMock<IDiscoveryResultsService>().Verify(
            s => s.MarkStaged(It.IsAny<Guid[]>(), It.Is<IReadOnlyList<DiscoverySubmitItemOutcome>>(x => x.Count == 1)),
            Times.Once);
        _mocker.GetMock<IDiscoveryUrlSubmitter>().Verify(
            s => s.Submit(It.IsAny<DiscoveryResult>(), It.IsAny<IndexingContext>(), It.IsAny<SubmitOptions>()),
            Times.Never);
    }

    [Theory(DisplayName =
        "A supervised pick that matches the catalogue, or cannot be staged without a curator, is reported as needing a curator.")]
    [InlineData(StageOutcomeKind.AlreadyInCatalogue)]
    [InlineData(StageOutcomeKind.Rejected)]
    public async Task unstageable_pick_needs_a_curator(StageOutcomeKind kind)
    {
        // Arrange
        StageReturns(new StageOutcome(kind));

        // Act
        var result = await Stage(Request(_picked.Id));

        // Assert
        var item = result.Outcome!.Results.Should().ContainSingle().Subject;
        item.Message.Should().Be(DiscoverySubmitItemOutcomeMessages.NeedsCurator);
        item.StagedSubmissionId.Should().BeNull();
    }

    [Fact(DisplayName =
        "A note on a card that was not picked is refused before anything is claimed, so no note is silently lost.")]
    public async Task note_on_an_unpicked_card_is_refused()
    {
        // Arrange
        var request = Request(_picked.Id);
        request.SubmitterItems = [new() { ResultId = _unpicked.Id, Note = _fixture.Create<string>() }];

        // Act
        var result = await Stage(request);

        // Assert
        result.Status.Should().Be(DiscoveryCurationSubmitStatus.InvalidRequest);
        result.UnknownResultIds.Should().Equal(_unpicked.Id);
        _mocker.GetMock<IDiscoveryResultsService>().Verify(
            s => s.TryClaimForProcessing(It.IsAny<Guid[]>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact(DisplayName =
        "A repeat of a supervised submit answers with the staged items it already made, even once the report is closed.")]
    public async Task repeat_answers_with_the_same_items()
    {
        // Arrange
        var stagedId = _fixture.Create<Guid>();
        _picked.AcceptedStagedSubmissionId = stagedId;
        _document.State = DiscoveryResultsDocumentState.Processed;

        // Act
        var result = await Stage(Request(_picked.Id));

        // Assert
        result.Outcome!.Results.Should().ContainSingle().Which.StagedSubmissionId.Should().Be(stagedId);
        _mocker.GetMock<IDiscoveryResultsService>().Verify(
            s => s.TryClaimForProcessing(It.IsAny<Guid[]>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    private DiscoveryResultsService Results()
    {
        _mocker.GetMock<IDiscoveryResultsRepository>()
            .Setup(r => r.GetByIds(It.IsAny<IEnumerable<Guid>>()))
            .Returns(Items(new[] { _document }));
        _mocker.GetMock<IDiscoveryResultsRepository>()
            .Setup(r => r.GetById(_document.Id))
            .ReturnsAsync(_document);
        return _mocker.CreateInstance<DiscoveryResultsService>();
    }

    private DiscoverySubmitItemOutcome StagedOutcome(Guid resultId) =>
        new(resultId, null, null, DiscoverySubmitItemOutcomeMessages.Staged,
            StagedSubmissionId: _fixture.Create<Guid>());

    [Theory(DisplayName =
        "A report with an unpicked card stays open in the room; one whose every card is staged is closed.")]
    [InlineData(false, DiscoveryResultsDocumentState.Unprocessed)]
    [InlineData(true, DiscoveryResultsDocumentState.Processed)]
    public async Task report_stays_open_while_a_card_is_unpicked(bool pickAll, DiscoveryResultsDocumentState expected)
    {
        // Arrange
        _document.State = DiscoveryResultsDocumentState.Processed;
        var sut = Results();
        Guid[] picks = pickAll ? [_picked.Id, _unpicked.Id] : [_picked.Id];

        // Act
        await sut.MarkStaged([_document.Id], picks.Select(StagedOutcome).ToArray());

        // Assert
        _document.State.Should().Be(expected);
        _picked.IsStaged.Should().BeTrue();
        _unpicked.State.Should().Be(pickAll ? DiscoveryResultState.Accepted : null);
    }

    [Fact(DisplayName = "A pick that needs a curator stays an open card, marked as needing one.")]
    public async Task card_needing_a_curator_is_marked()
    {
        // Arrange
        var sut = Results();

        // Act
        await sut.MarkStaged([_document.Id],
            [new DiscoverySubmitItemOutcome(_picked.Id, null, null, DiscoverySubmitItemOutcomeMessages.NeedsCurator)]);

        // Assert
        _picked.NeedsCurator.Should().BeTrue();
        _picked.IsStaged.Should().BeFalse();
        _document.State.Should().Be(DiscoveryResultsDocumentState.Unprocessed);
    }

    [Fact(DisplayName = "A curator submitting the report's other cards leaves an already staged card's staged id alone.")]
    public async Task curator_submit_keeps_the_staged_card()
    {
        // Arrange
        var stagedId = _fixture.Create<Guid>();
        _picked.AcceptedStagedSubmissionId = stagedId;
        _picked.State = DiscoveryResultState.Accepted;
        _document.State = DiscoveryResultsDocumentState.Processed;
        var sut = Results();

        // Act
        await sut.MarkAsProcessed([_document.Id], [], [], []);

        // Assert
        _picked.State.Should().Be(DiscoveryResultState.Accepted);
        _picked.AcceptedStagedSubmissionId.Should().Be(stagedId);
        _unpicked.State.Should().Be(DiscoveryResultState.Rejected);
    }

    [Theory(DisplayName =
        "Converting a held submission stages its picks and hands the report back; a pick that errors leaves it held.")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task held_picks_are_staged(bool errors)
    {
        // Arrange
        _document.State = DiscoveryResultsDocumentState.PendingSupervisor;
        StageReturns(errors
            ? new StageOutcome(StageOutcomeKind.Disabled)
            : StageOutcome.Staged(_fixture.Create<Guid>()));

        // Act
        var converted = await StageHeld();

        // Assert
        converted.Should().Be(!errors);
        _mocker.GetMock<IDiscoveryResultsService>().Verify(
            s => s.MarkStaged(It.IsAny<Guid[]>(), It.IsAny<IReadOnlyList<DiscoverySubmitItemOutcome>>()),
            errors ? Times.Never() : Times.Once());
    }

    [Fact(DisplayName = "Converting touches nothing when the report is no longer held.")]
    public async Task released_report_is_left_alone()
    {
        // Arrange
        _document.State = DiscoveryResultsDocumentState.Unprocessed;

        // Act
        var converted = await StageHeld();

        // Assert
        converted.Should().BeTrue();
        _mocker.GetMock<IDiscoveryResultsService>().Verify(
            s => s.MarkStaged(It.IsAny<Guid[]>(), It.IsAny<IReadOnlyList<DiscoverySubmitItemOutcome>>()), Times.Never);
    }

    private Task<bool> StageHeld() =>
        _mocker.CreateDiscoveryCurationSubmitService(staging: true).StageHeldAsync(
            [_document.Id], [_picked.Id], Request().StagingSubmitter!,
            new Dictionary<Guid, StagedSubmitterNotes>(), CancellationToken.None);

    [Fact(DisplayName = "A staged card is no longer listed in the Discovery room.")]
    public async Task staged_card_leaves_the_room()
    {
        // Arrange
        _picked.AcceptedStagedSubmissionId = _fixture.Create<Guid>();
        _mocker.GetMock<IDiscoveryResultsRepository>().Setup(r => r.GetAllUnprocessed())
            .Returns(Items(new[] { _document }));
        _mocker.GetMock<IDiscoveryResultsRepository>().Setup(r => r.GetAllPendingSupervisor())
            .Returns(Items(Array.Empty<DiscoveryResultsDocument>()));
        _mocker.GetMock<IDiscoveryResultDeduplicator>()
            .Setup(d => d.Deduplicate(It.IsAny<IEnumerable<DiscoveryResult>>()))
            .Returns((IEnumerable<DiscoveryResult> r) => r.ToList());
        var sut = _mocker.CreateInstance<DiscoveryResultsService>();

        // Act
        var data = await sut.Get(false, CancellationToken.None);

        // Assert
        data.Results.Select(x => x.Id).Should().Equal(_unpicked.Id);
    }
}
