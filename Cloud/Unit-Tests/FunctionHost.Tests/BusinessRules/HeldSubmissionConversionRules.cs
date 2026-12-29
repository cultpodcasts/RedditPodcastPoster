using Api.Models;
using Api.Services.Discovery;
using AutoFixture;
using FluentAssertions;
using Microsoft.Extensions.Options;
using Moq;
using Moq.AutoMock;
using RedditPodcastPoster.UrlSubmission.Staging;
using RedditPodcastPoster.Models.Discovery;
using RedditPodcastPoster.Models.StagedSubmissions;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using Xunit;

namespace FunctionHost.Tests.BusinessRules;

/// <summary>#2253: submissions held when <c>submitStaging</c> goes on are turned into staged items and retired.</summary>
public class HeldSubmissionConversionRules
{
    private readonly Fixture _fixture = new();
    private readonly AutoMocker _mocker = new();
    private readonly List<DiscoverySubmissionApplyQueueMessage> _queued = [];
    private readonly DiscoverySubmission _submission;
    private bool _staged = true;

    public HeldSubmissionConversionRules()
    {
        _submission = Held();
        _mocker.Use(TimeProvider.System);
        var repository = _mocker.GetMock<IDiscoverySubmissionsRepository>();
        repository.Setup(r => r.GetById(_submission.Id, It.IsAny<CancellationToken>())).ReturnsAsync(_submission);
        repository.Setup(r => r.GetByStatus(It.IsAny<DiscoverySubmissionStatus>(), It.IsAny<CancellationToken>()))
            .Returns((DiscoverySubmissionStatus status, CancellationToken _) =>
                Items(_submission.Status == status ? [_submission] : []));
        repository.Setup(r => r.TryReplace(It.IsAny<DiscoverySubmission>(), It.IsAny<string>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => _fixture.Create<string>());
        _mocker.GetMock<IDiscoverySubmissionApplyQueue>()
            .Setup(q => q.EnqueueAsync(It.IsAny<DiscoverySubmissionApplyQueueMessage>(), It.IsAny<CancellationToken>()))
            .Callback<DiscoverySubmissionApplyQueueMessage, CancellationToken>((m, _) => _queued.Add(m));
        _mocker.GetMock<IDiscoveryCurationSubmitService>()
            .Setup(s => s.StageHeldAsync(It.IsAny<Guid[]>(), It.IsAny<Guid[]>(),
                It.IsAny<StagedSubmissionSubmitter>(), It.IsAny<IReadOnlyDictionary<Guid, StagedSubmitterNotes>>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => _staged);
    }

    [Fact(DisplayName =
        "converting stages the submitter's picks under the submitter, with their notes and supervisors, and retires the submission as Released")]
    public async Task held_submission_is_staged_and_retired()
    {
        // Arrange
        var sut = Sut(enabled: true);

        // Act
        var result = await sut.ConvertHeldToStaged(Admin(), CancellationToken.None);
        await sut.ProcessQueued(_queued.Single(), CancellationToken.None);

        // Assert
        result.Queued.Should().Be(1);
        var pick = _submission.SubmitterAcceptedResultIds.Single();
        _mocker.GetMock<IDiscoveryCurationSubmitService>().Verify(s => s.StageHeldAsync(
            _submission.DiscoveryResultsDocumentIds,
            It.Is<Guid[]>(x => x.SequenceEqual(new[] { pick })),
            It.Is<StagedSubmissionSubmitter>(x => x.Subject == _submission.SubmitterSubject && x.Supervised &&
                                                  x.SupervisorSubjects == _submission.SupervisorSubjects),
            It.Is<IReadOnlyDictionary<Guid, StagedSubmitterNotes>>(x =>
                x[pick].SubmissionNote == _submission.SubmissionNote),
            It.IsAny<CancellationToken>()), Times.Once);
        _submission.Status.Should().Be(DiscoverySubmissionStatus.Released);
        _submission.ReleaseReason.Should().Be(DiscoverySubmissionReviewService.ConvertedReason);
    }

    [Fact(DisplayName = "a supervisor's saved final set is what gets converted, not the submitter's")]
    public async Task reviewed_set_wins()
    {
        // Arrange
        _submission.SupervisorAcceptedResultIds = [_fixture.Create<Guid>()];
        var sut = Sut(enabled: true);

        // Act
        await sut.ConvertHeldToStaged(Admin(), CancellationToken.None);

        // Assert
        _submission.InProgressResultIds.Should().Equal(_submission.SupervisorAcceptedResultIds);
    }

    [Fact(DisplayName = "a submission whose picks could not all be staged stays held and can be converted again")]
    public async Task failed_conversion_keeps_the_submission_held()
    {
        // Arrange
        _staged = false;
        var sut = Sut(enabled: true);
        await sut.ConvertHeldToStaged(Admin(), CancellationToken.None);

        // Act
        await sut.ProcessQueued(_queued.Single(), CancellationToken.None);

        // Assert
        _submission.Status.Should().Be(DiscoverySubmissionStatus.Pending);
        _submission.ApplyError.Should().Be(DiscoverySubmissionReviewService.ConvertIncompleteMessage);
        _submission.InProgressOperation.Should().BeNull();
    }

    [Theory(DisplayName = "with submitStaging off, or for a caller who is not an admin, nothing is queued")]
    [InlineData(false, true, DiscoverySubmissionCommandStatus.NotFound)]
    [InlineData(true, false, DiscoverySubmissionCommandStatus.Forbidden)]
    public async Task conversion_is_gated(bool enabled, bool admin, DiscoverySubmissionCommandStatus expected)
    {
        // Arrange
        var sut = Sut(enabled);

        // Act
        var result = await sut.ConvertHeldToStaged(admin ? Admin() : Supervisor(), CancellationToken.None);

        // Assert
        result.Status.Should().Be(expected);
        _queued.Should().BeEmpty();
    }

    [Fact(DisplayName = "a submission part-way through an apply is not converted and is reported as needing attention")]
    public async Task partly_applied_is_left()
    {
        // Arrange
        _submission.Status = DiscoverySubmissionStatus.PartiallyApplied;
        var sut = Sut(enabled: true);

        // Act
        var result = await sut.ConvertHeldToStaged(Admin(), CancellationToken.None);

        // Assert
        result.NeedsAttention.Should().Be(1);
        _queued.Should().BeEmpty();
    }

    private DiscoverySubmissionReviewService Sut(bool enabled)
    {
        _mocker.Use(Options.Create(new SubmitStagingOptions { Enabled = enabled }));
        return _mocker.CreateInstance<DiscoverySubmissionReviewService>();
    }

    private SupervisionCaller Admin() => new(_fixture.Create<string>(), IsAdmin: true, IsSupervisor: false);

    private SupervisionCaller Supervisor() => new(_fixture.Create<string>(), IsAdmin: false, IsSupervisor: true);

    private DiscoverySubmission Held() => new()
    {
        Id = _fixture.Create<Guid>(),
        Status = DiscoverySubmissionStatus.Pending,
        SubmitterSubject = _fixture.Create<string>(),
        SupervisorSubjects = [_fixture.Create<string>()],
        SubmissionNote = _fixture.Create<string>(),
        DiscoveryResultsDocumentIds = [_fixture.Create<Guid>()],
        SubmitterAcceptedResultIds = [_fixture.Create<Guid>()],
        ETag = _fixture.Create<string>()
    };

    private static async IAsyncEnumerable<DiscoverySubmission> Items(DiscoverySubmission[] items)
    {
        foreach (var item in items)
        {
            yield return item;
        }

        await Task.CompletedTask;
    }
}
