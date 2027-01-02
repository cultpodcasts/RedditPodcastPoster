using Api.Dtos;
using Api.Dtos.Extensions;
using Api.Models;
using Api.Services.LateUploads;
using FluentAssertions;
using Microsoft.Extensions.Options;
using Moq;
using Moq.AutoMock;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.Models.LateUploads;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using RedditPodcastPoster.PushSubscriptions.Configuration;
using RedditPodcastPoster.PushSubscriptions.Models;
using RedditPodcastPoster.PushSubscriptions.Publishers;
using Xunit;

namespace FunctionHost.Tests.BusinessRules.LateUploads;

/// <summary>#2308: who may decide a held late upload, and when the choice reaches the catalogue.</summary>
public class LateUploadDecisionRules
{
    private readonly DomainTestFixture _fixture = new();
    private readonly AutoMocker _mocker = new();
    private readonly List<(LateUploadHoldState State, LateUploadChoice? Choice)> _writes = [];
    private readonly List<LateUploadChoice> _applied = [];
    private readonly LateUploadHold _hold;
    private bool _replaceSucceeds = true;
    private string? _refusal;

    public LateUploadDecisionRules()
    {
        _hold = new LateUploadHold
        {
            Id = _fixture.CreateGuid(),
            PodcastId = _fixture.CreateGuid(),
            Candidates = [new LateUploadCandidate { EpisodeId = _fixture.CreateGuid() }]
        };
        _mocker.Use(Options.Create(new DiscoveryReviewNotificationsOptions { Enabled = true }));
        var store = _mocker.GetMock<ILateUploadHoldStore>();
        store.Setup(x => x.Get(_hold.Id, It.IsAny<CancellationToken>())).ReturnsAsync(() => _hold);
        store.Setup(x => x.ListUndecided(It.IsAny<CancellationToken>())).ReturnsAsync(() => [_hold]);
        store.Setup(x => x.TryReplace(_hold, It.IsAny<CancellationToken>()))
            .Callback(() => _writes.Add((_hold.State, _hold.Decision?.Choice)))
            .ReturnsAsync(() => _replaceSucceeds);
        store.Setup(x => x.Save(_hold, It.IsAny<CancellationToken>()))
            .Callback(() => _writes.Add((_hold.State, _hold.Decision?.Choice)))
            .Returns(Task.CompletedTask);
        _mocker.GetMock<ILateUploadApplier>()
            .Setup(x => x.ApplyAsync(_hold, It.IsAny<CancellationToken>()))
            .Callback(() => _applied.Add(_hold.Decision!.Choice))
            .ReturnsAsync(() => _refusal);
    }

    private LateUploadService Sut() => _mocker.CreateInstance<LateUploadService>();

    private LateUploadCaller Curator(string? subject = null) =>
        new(new SupervisionCaller(subject ?? _fixture.Create<string>(), false, false), true, false, []);

    private LateUploadCaller Supervised(string subject, params string[] supervisors) =>
        new(new SupervisionCaller(subject, false, false), true, true, supervisors);

    private LateUploadCaller Supervisor(string subject) =>
        new(new SupervisionCaller(subject, false, true), true, false, []);

    private Task<LateUploadCommandResult> Decide(LateUploadCaller caller, LateUploadChoice choice, Guid? episodeId = null) =>
        Sut().DecideAsync(new LateUploadDecideRoute(_hold.Id, choice, episodeId), caller, CancellationToken.None);

    private void Propose(string submitter, LateUploadChoice choice, params string[] supervisors)
    {
        _hold.State = LateUploadHoldState.AwaitingApproval;
        _hold.Proposal = new LateUploadProposal
        {
            Choice = choice,
            SubmitterSubject = submitter,
            SupervisorSubjects = supervisors.Length > 0 ? supervisors : null
        };
    }

    [Theory(DisplayName =
        "A curator's choice (same episode, new episode or do not add) is claimed, applied and then recorded as decided.")]
    [InlineData(LateUploadChoice.SameEpisode)]
    [InlineData(LateUploadChoice.NewEpisode)]
    [InlineData(LateUploadChoice.DoNotAdd)]
    public async Task curator_decides(LateUploadChoice choice)
    {
        // Arrange
        var episodeId = choice == LateUploadChoice.SameEpisode ? _hold.Candidates[0].EpisodeId : (Guid?) null;

        // Act
        var result = await Decide(Curator(), choice, episodeId);

        // Assert
        result.Status.Should().Be(LateUploadCommandStatus.Accepted);
        _applied.Should().Equal(choice);
        _writes.Should().Equal((LateUploadHoldState.Applying, choice), (LateUploadHoldState.Decided, choice));
    }

    [Fact(DisplayName =
        "A supervised curator's choice is not applied: it waits for a supervisor, and supervisors are notified.")]
    public async Task supervised_choice_is_held()
    {
        // Arrange
        var submitter = _fixture.Create<string>();
        var supervisor = _fixture.Create<string>();

        // Act
        var result = await Decide(Supervised(submitter, supervisor), LateUploadChoice.DoNotAdd);

        // Assert
        result.Status.Should().Be(LateUploadCommandStatus.Accepted);
        _applied.Should().BeEmpty();
        _hold.State.Should().Be(LateUploadHoldState.AwaitingApproval);
        _hold.Proposal.Should().BeEquivalentTo(
            new { Choice = LateUploadChoice.DoNotAdd, SubmitterSubject = submitter, SupervisorSubjects = new[] { supervisor } });
        _mocker.GetMock<INotificationPublisher>().Verify(
            x => x.SendLateUploadApprovalNotification(It.IsAny<LateUploadApprovalNotification>()), Times.Once);
    }

    [Theory(DisplayName =
        "A supervisor may approve a supervised choice by sending it, or settle the upload with a different choice.")]
    [InlineData(LateUploadChoice.NewEpisode)]
    [InlineData(LateUploadChoice.DoNotAdd)]
    public async Task supervisor_approves_or_replaces(LateUploadChoice sent)
    {
        // Arrange
        Propose(_fixture.Create<string>(), LateUploadChoice.NewEpisode);

        // Act
        var result = await Decide(Supervisor(_fixture.Create<string>()), sent);

        // Assert
        result.Status.Should().Be(LateUploadCommandStatus.Accepted);
        _applied.Should().Equal(sent);
        _hold.State.Should().Be(LateUploadHoldState.Decided);
    }

    [Fact(DisplayName = "A curator who is not a supervisor cannot settle a choice that waits for a supervisor.")]
    public async Task curator_cannot_approve()
    {
        // Arrange
        Propose(_fixture.Create<string>(), LateUploadChoice.NewEpisode);

        // Act
        var result = await Decide(Curator(), LateUploadChoice.NewEpisode);

        // Assert
        result.Status.Should().Be(LateUploadCommandStatus.Forbidden);
        _writes.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "When the supervised curator has named supervisors, another supervisor cannot approve their choice.")]
    public async Task only_named_supervisors_approve()
    {
        // Arrange
        Propose(_fixture.Create<string>(), LateUploadChoice.NewEpisode, _fixture.Create<string>());

        // Act
        var result = await Decide(Supervisor(_fixture.Create<string>()), LateUploadChoice.NewEpisode);

        // Assert
        result.Status.Should().Be(LateUploadCommandStatus.Forbidden);
        _applied.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "While a supervised choice waits, repeating it is accepted and any other supervised choice is a conflict.")]
    public async Task second_supervised_choice_conflicts()
    {
        // Arrange
        var submitter = _fixture.Create<string>();
        Propose(submitter, LateUploadChoice.NewEpisode);

        // Act
        var repeat = await Decide(Supervised(submitter), LateUploadChoice.NewEpisode);
        var other = await Decide(Supervised(_fixture.Create<string>()), LateUploadChoice.DoNotAdd);

        // Assert
        repeat.Status.Should().Be(LateUploadCommandStatus.Accepted);
        other.Status.Should().Be(LateUploadCommandStatus.Conflict);
        _writes.Should().BeEmpty();
    }

    [Theory(DisplayName =
        "Same episode needs the id of one of the candidates and the other choices take no episode id.")]
    [InlineData(LateUploadChoice.SameEpisode, false)]
    [InlineData(LateUploadChoice.SameEpisode, true)]
    [InlineData(LateUploadChoice.NewEpisode, true)]
    [InlineData(LateUploadChoice.DoNotAdd, true)]
    public async Task choice_and_episode_id_must_agree(LateUploadChoice choice, bool sendStranger)
    {
        // Arrange
        var episodeId = sendStranger ? _fixture.CreateGuid() : (Guid?) null;

        // Act
        var result = await Decide(Curator(), choice, episodeId);

        // Assert
        result.Status.Should().Be(LateUploadCommandStatus.BadRequest);
        _writes.Should().BeEmpty();
    }

    [Fact(DisplayName = "A decided upload accepts a repeat of the same choice and refuses any other.")]
    public async Task decided_is_terminal()
    {
        // Arrange
        _hold.State = LateUploadHoldState.Decided;
        _hold.Decision = new LateUploadDecision { Choice = LateUploadChoice.NewEpisode };

        // Act
        var repeat = await Decide(Curator(), LateUploadChoice.NewEpisode);
        var other = await Decide(Curator(), LateUploadChoice.DoNotAdd);

        // Assert
        repeat.Status.Should().Be(LateUploadCommandStatus.Accepted);
        other.Status.Should().Be(LateUploadCommandStatus.Conflict);
        _writes.Should().BeEmpty();
        _applied.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "Nothing is applied when the upload changed after it was read, so two choices cannot both reach the catalogue.")]
    public async Task lost_claim_applies_nothing()
    {
        // Arrange
        _replaceSucceeds = false;

        // Act
        var result = await Decide(Curator(), LateUploadChoice.NewEpisode);

        // Assert
        result.Status.Should().Be(LateUploadCommandStatus.Conflict);
        _applied.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "While a choice is being applied only that same choice may be sent again, which finishes an interrupted apply.")]
    public async Task applying_allows_only_the_same_choice()
    {
        // Arrange
        _hold.State = LateUploadHoldState.Applying;
        _hold.Decision = new LateUploadDecision { Choice = LateUploadChoice.NewEpisode };

        // Act
        var other = await Decide(Curator(), LateUploadChoice.DoNotAdd);
        var retry = await Decide(Curator(), LateUploadChoice.NewEpisode);

        // Assert
        other.Status.Should().Be(LateUploadCommandStatus.Conflict);
        retry.Status.Should().Be(LateUploadCommandStatus.Accepted);
        _applied.Should().Equal(LateUploadChoice.NewEpisode);
    }

    [Theory(DisplayName =
        "A choice that cannot be applied, or fails before any write, leaves the upload held as it was before: open, or awaiting approval.")]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task failed_apply_keeps_the_upload_held(bool throws, bool proposed)
    {
        // Arrange
        if (proposed)
        {
            Propose(_fixture.Create<string>(), LateUploadChoice.NewEpisode);
        }

        _refusal = _fixture.Create<string>();
        if (throws)
        {
            _mocker.GetMock<ILateUploadApplier>()
                .Setup(x => x.ApplyAsync(_hold, It.IsAny<CancellationToken>()))
                .ThrowsAsync(new InvalidOperationException());
        }

        var caller = proposed ? Supervisor(_fixture.Create<string>()) : Curator();

        // Act
        var result = await Decide(caller, LateUploadChoice.NewEpisode);

        // Assert
        result.Status.Should().Be(throws ? LateUploadCommandStatus.Failed : LateUploadCommandStatus.Conflict);
        _hold.State.Should().Be(proposed ? LateUploadHoldState.AwaitingApproval : LateUploadHoldState.Open);
        _hold.Decision.Should().BeNull();
    }

    [Fact(DisplayName =
        "When the apply fails after the episode may have been written, the upload stays applying and do not add is not accepted.")]
    public async Task failure_after_a_write_keeps_applying()
    {
        // Arrange
        _mocker.GetMock<ILateUploadApplier>()
            .Setup(x => x.ApplyAsync(_hold, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new LateUploadWriteException(new InvalidOperationException()));

        // Act
        var failed = await Decide(Curator(), LateUploadChoice.NewEpisode);
        var doNotAdd = await Decide(Curator(), LateUploadChoice.DoNotAdd);

        // Assert
        failed.Status.Should().Be(LateUploadCommandStatus.Failed);
        doNotAdd.Status.Should().Be(LateUploadCommandStatus.Conflict);
        _hold.State.Should().Be(LateUploadHoldState.Applying);
        _hold.Decision!.Choice.Should().Be(LateUploadChoice.NewEpisode);
    }

    [Fact(DisplayName =
        "A retry of an interrupted apply that fails again stays applying, because the earlier attempt may have written.")]
    public async Task failed_retry_keeps_applying()
    {
        // Arrange
        _hold.State = LateUploadHoldState.Applying;
        _hold.Decision = new LateUploadDecision { Choice = LateUploadChoice.NewEpisode };
        _mocker.GetMock<ILateUploadApplier>()
            .Setup(x => x.ApplyAsync(_hold, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException());

        // Act
        var result = await Decide(Curator(), LateUploadChoice.NewEpisode);

        // Assert
        result.Status.Should().Be(LateUploadCommandStatus.Failed);
        _hold.State.Should().Be(LateUploadHoldState.Applying);
    }

    [Fact(DisplayName = "A choice sent as a number that is no choice is treated as missing, so it is a bad request.")]
    public async Task unknown_choice_number_is_missing()
    {
        // Arrange
        var sent = (LateUploadChoiceDto) (Enum.GetValues<LateUploadChoiceDto>().Length + _fixture.Create<byte>());

        // Act
        var result = await Sut().DecideAsync(
            new LateUploadDecideRoute(_hold.Id, sent.ToModel(), null), Curator(), CancellationToken.None);

        // Assert
        result.Status.Should().Be(LateUploadCommandStatus.BadRequest);
        _applied.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "The list says who may choose: a curator or supervised curator on an open upload; only a supervisor once a supervised choice waits.")]
    public async Task list_says_who_may_choose()
    {
        // Arrange
        var submitter = _fixture.Create<string>();
        var callers = new[]
        {
            Curator(), Supervised(submitter), Supervisor(_fixture.Create<string>())
        };

        // Act
        var open = new List<bool>();
        foreach (var caller in callers)
        {
            open.Add((await Sut().ListAsync(caller, CancellationToken.None)).Single().CanDecide);
        }

        Propose(submitter, LateUploadChoice.NewEpisode);
        var waiting = new List<bool>();
        foreach (var caller in callers)
        {
            waiting.Add((await Sut().ListAsync(caller, CancellationToken.None)).Single().CanDecide);
        }

        // Assert
        open.Should().Equal(true, true, true);
        waiting.Should().Equal(false, false, true);
    }
}
