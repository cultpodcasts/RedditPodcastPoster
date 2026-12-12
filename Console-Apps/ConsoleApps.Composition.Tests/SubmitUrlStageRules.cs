using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using RedditPodcastPoster.Models.StagedSubmissions;
using RedditPodcastPoster.PodcastServices.Abstractions.Models;
using RedditPodcastPoster.UrlSubmission.Models;
using RedditPodcastPoster.UrlSubmission.Staging;
using SubmitUrl;
using Xunit;

namespace ConsoleApps.Composition.Tests;

/// <summary><c>SubmitUrl --stage</c> (#1689 / S17). All URLs are synthetic.</summary>
public class SubmitUrlStageRules
{
    private static readonly Uri Url = new("https://open.spotify.com/episode/synthetic1");
    private readonly Mock<IStagedSubmissionService> _staging = new();

    private SubmitUrlStager Build(bool enabled) => new(_staging.Object,
        Options.Create(new SubmitStagingOptions { Enabled = enabled }), NullLogger<SubmitUrlStager>.Instance);

    private static SubmitOptions NoPodcastSubmitOptions() => new(null, false);

    private void StageReturns(StageOutcome outcome) =>
        _staging.Setup(s => s.Stage(It.IsAny<Uri>(), It.IsAny<StagedSubmissionSubmitter>(),
                It.IsAny<IndexingContext>(), It.IsAny<SubmitOptions>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(outcome);

    [Fact(DisplayName =
        "With submitStaging off, --stage fails clearly before anything runs, so the flag is never silently ignored and nothing is persisted.")]
    public void flag_off_stage_fails_clearly()
    {
        // Arrange
        var sut = Build(enabled: false);

        // Act
        var act = () => sut.Validate(new SubmitUrlRequest { Stage = true });

        // Assert
        act.Should().Throw<InvalidOperationException>().WithMessage("*submitStaging:Enabled*");
        _staging.VerifyNoOtherCalls();
    }

    [Theory(DisplayName =
        "--stage cannot be combined with --dry-run, --refresh-meta or --episode-id, because those either write nothing or refresh existing episodes immediately.")]
    [InlineData("dry")]
    [InlineData("refresh")]
    [InlineData("episode")]
    public void stage_rejects_incompatible_options(string option)
    {
        // Arrange
        var sut = Build(enabled: true);
        var request = new SubmitUrlRequest
        {
            Stage = true,
            DryRun = option == "dry",
            RefreshMeta = option == "refresh",
            EpisodeIds = option == "episode" ? [Guid.NewGuid()] : null
        };

        // Act
        var act = () => sut.Validate(request);

        // Assert
        act.Should().Throw<InvalidOperationException>();
    }

    [Fact(DisplayName =
        "With the flag on, --stage stages the URL as the CLI operator through the staging service and reports a staged outcome, writing nothing to the catalogue itself.")]
    public async Task stage_writes_a_staged_item()
    {
        // Arrange
        var id = Guid.NewGuid();
        StageReturns(StageOutcome.Staged(id));
        _staging.Setup(s => s.Get(id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new StagedSubmission
            {
                Id = id, SubmittedUrl = Url,
                Submitter = new StagedSubmissionSubmitter { Subject = SubmitUrlStager.OperatorSubject, Permission = "curate" }
            });
        var sut = Build(enabled: true);
        sut.Validate(new SubmitUrlRequest { Stage = true });

        // Act
        var outcome = await sut.Stage(Url, NoPodcastSubmitOptions(), new IndexingContext(), CancellationToken.None);

        // Assert
        outcome.Kind.Should().Be(StageOutcomeKind.Staged);
        outcome.StagedSubmissionId.Should().Be(id);
        _staging.Verify(s => s.Stage(Url,
            It.Is<StagedSubmissionSubmitter>(x => x.Subject == SubmitUrlStager.OperatorSubject),
            It.IsAny<IndexingContext>(), It.IsAny<SubmitOptions>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Theory(DisplayName =
        "A rejected URL (for example BBC /news/) and an immediate outcome (enrich, already exists) do not stage and do not report a staged id.")]
    [InlineData(StageOutcomeKind.Rejected)]
    [InlineData(StageOutcomeKind.Immediate)]
    public async Task rejects_and_immediate_do_not_stage(StageOutcomeKind kind)
    {
        // Arrange
        StageReturns(kind == StageOutcomeKind.Rejected
            ? StageOutcome.Rejected("synthetic rejection")
            : StageOutcome.Immediate(new SubmitResult(SubmitResultState.None, SubmitResultState.None)));
        var sut = Build(enabled: true);

        // Act
        var outcome = await sut.Stage(Url, NoPodcastSubmitOptions(), new IndexingContext(), CancellationToken.None);

        // Assert
        outcome.Kind.Should().Be(kind);
        outcome.StagedSubmissionId.Should().BeNull();
        _staging.Verify(s => s.Get(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
    }
}
