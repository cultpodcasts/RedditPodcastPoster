using FluentAssertions;
using Microsoft.Extensions.Options;
using Moq;
using Moq.AutoMock;
using Api.Models;
using Api.Services.SubmitUrl;
using RedditPodcastPoster.Catalogue.Authority;
using RedditPodcastPoster.EntitySearchIndexer.Services;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.Models.ContentKinds;
using RedditPodcastPoster.Models.StagedSubmissions;
using RedditPodcastPoster.PodcastServices.Abstractions.Models;
using RedditPodcastPoster.UrlSubmission.Categorisation;
using RedditPodcastPoster.UrlSubmission.Languages;
using RedditPodcastPoster.UrlSubmission.Models;
using RedditPodcastPoster.UrlSubmission.Staging;
using RedditPodcastPoster.UrlSubmission.Submitters;
using Xunit;

namespace FunctionHost.Tests.Api.Services;

/// <summary>
/// <c>X-Submit-Staging: 1</c> on <c>POST api/SubmitUrl</c> (#1813 / S8c): with the header and <c>submitStaging:Enabled</c>
/// the submit is staged through <see cref="IStagedSubmissionService"/>; every other request is exactly today's submit.
/// </summary>
public class SubmitUrlStagingRules
{
    private readonly DomainTestFixture _fixture = new();
    private readonly AutoMocker _mocker = new();
    private readonly List<SubmitOptions> _submitCalls = [];
    private readonly List<(StagedSubmissionSubmitter Submitter, SubmitOptions Options, IndexingContext Context)> _stageCalls = [];
    private StageOutcome _stageOutcome = StageOutcome.Rejected("not set");

    public SubmitUrlStagingRules()
    {
        _mocker.GetMock<IUrlSubmitter>()
            .Setup(s => s.Submit(It.IsAny<Uri>(), It.IsAny<IndexingContext>(), It.IsAny<SubmitOptions>()))
            .Callback<Uri, IndexingContext, SubmitOptions>((_, _, options) => _submitCalls.Add(options))
            .ReturnsAsync(() => EnrichedResult());
        _mocker.GetMock<IStagedSubmissionService>()
            .Setup(s => s.Stage(It.IsAny<Uri>(), It.IsAny<StagedSubmissionSubmitter>(),
                It.IsAny<IndexingContext>(), It.IsAny<SubmitOptions>(), It.IsAny<CancellationToken>()))
            .Callback<Uri, StagedSubmissionSubmitter, IndexingContext, SubmitOptions, CancellationToken>(
                (_, submitter, context, options, _) => _stageCalls.Add((submitter, options, context)))
            .ReturnsAsync(() => _stageOutcome);
        UseStaging(enabled: true);
    }

    private Guid _episodeId = Guid.NewGuid();

    private SubmitResult EnrichedResult() =>
        new(SubmitResultState.Enriched, SubmitResultState.None, Episode: new RedditPodcastPoster.Models.Episodes.Episode
        {
            Id = _episodeId
        });

    private void UseStaging(bool enabled) =>
        _mocker.Use<IOptions<SubmitStagingOptions>>(Options.Create(new SubmitStagingOptions { Enabled = enabled }));

    private Uri SpotifyUrl() => new($"https://open.spotify.com/episode/{_fixture.CreateYouTubeId()}");

    private StagedSubmissionSubmitter Submitter(string permission = "submit", string? subject = null) => new()
    {
        Subject = subject ?? _fixture.CreateTitle(),
        Permission = permission
    };

    private static StagedSubmissionGuess Guess(
        ContentKind kind = ContentKind.Episode,
        StagedSubmissionConfidence confidence = StagedSubmissionConfidence.Medium) =>
        new() { Kind = kind, Confidence = confidence };

    private Task<SubmitUrlResult> Submit(SubmitUrlRequest request) =>
        _mocker.CreateInstance<SubmitUrlService>().SubmitAsync(request, CancellationToken.None);

    private SubmitUrlRequest StagingRequest(StagedSubmissionSubmitter? submitter = null) => new()
    {
        Url = SpotifyUrl(),
        StageRequested = true,
        StagingSubmitter = submitter ?? Submitter()
    };

    [Theory(DisplayName =
        "Without the X-Submit-Staging header the submit runs exactly as today, flag on or off: the stager is never called and the persisting submit runs once.")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task without_the_header_the_submit_is_unchanged(bool flagOn)
    {
        // Arrange
        UseStaging(flagOn);
        var request = new SubmitUrlRequest { Url = SpotifyUrl(), StageRequested = false, StagingSubmitter = Submitter() };

        // Act
        var result = await Submit(request);

        // Assert
        result.Status.Should().Be(SubmitUrlStatus.Ok);
        _submitCalls.Should().ContainSingle();
        _mocker.GetMock<IStagedSubmissionService>().VerifyNoOtherCalls();
    }

    [Fact(DisplayName =
        "With submitStaging off the header is ignored: no staged outcome is returned and the persisting submit runs as today.")]
    public async Task with_the_flag_off_the_header_is_ignored()
    {
        // Arrange
        UseStaging(enabled: false);

        // Act
        var result = await Submit(StagingRequest());

        // Assert
        result.Status.Should().Be(SubmitUrlStatus.Ok);
        result.Staged.Should().BeNull();
        _submitCalls.Should().ContainSingle();
        _mocker.GetMock<IStagedSubmissionService>().VerifyNoOtherCalls();
    }

    [Fact(DisplayName =
        "Header on and flag on: a new link stages, no persisting submit and no search indexing runs, and the result carries the staged outcome only (#1813).")]
    public async Task header_and_flag_on_stage_and_write_nothing()
    {
        // Arrange
        var stagedId = _fixture.CreateGuid();
        _stageOutcome = StageOutcome.Staged(stagedId, Guess(ContentKind.Episode, StagedSubmissionConfidence.Low));

        // Act
        var result = await Submit(StagingRequest());

        // Assert
        result.Status.Should().Be(SubmitUrlStatus.Staged);
        result.Staged!.StagedSubmissionId.Should().Be(stagedId);
        result.Staged.Guess!.Confidence.Should().Be(StagedSubmissionConfidence.Low);
        result.Result.Should().BeNull();
        _submitCalls.Should().BeEmpty();
        _mocker.GetMock<IEpisodeSearchIndexerService>().VerifyNoOtherCalls();
    }

    [Fact(DisplayName =
        "The staged submit is attributed to the submitter the handler set and passes the same options as the immediate submit (match-other-services, podcast id, indexing flags).")]
    public async Task staging_uses_the_submitter_and_the_same_submit_options()
    {
        // Arrange
        _stageOutcome = StageOutcome.Staged(_fixture.CreateGuid(), Guess());
        var submitter = Submitter("curate");
        var request = StagingRequest(submitter);
        request.PodcastId = _fixture.CreateGuid();

        // Act
        await Submit(request);

        // Assert
        var call = _stageCalls.Should().ContainSingle().Subject;
        call.Submitter.Should().BeSameAs(submitter);
        call.Options.MatchOtherServices.Should().BeTrue();
        call.Options.CreatePodcast.Should().BeFalse();
        call.Options.PodcastId.Should().Be(request.PodcastId);
        call.Options.EnforceLanguageGate.Should().BeTrue();
        call.Context.SkipPodcastDiscovery.Should().BeFalse();
        call.Context.SkipExpensiveYouTubeQueries.Should().BeFalse();
        call.Context.SkipExpensiveSpotifyQueries.Should().BeFalse();
    }

    [Fact(DisplayName =
        "A repeat stage by the same subject (AlreadyStaged) answers with the same staged id, so the call is idempotent.")]
    public async Task a_repeat_stage_returns_the_same_id()
    {
        // Arrange
        var stagedId = _fixture.CreateGuid();
        _stageOutcome = StageOutcome.AlreadyStaged(stagedId, Guess());

        // Act
        var result = await Submit(StagingRequest());

        // Assert
        result.Status.Should().Be(SubmitUrlStatus.Staged);
        result.Staged!.StagedSubmissionId.Should().Be(stagedId);
    }

    [Fact(DisplayName =
        "A submit-only caller whose link another subject already staged gets an already-awaiting-review conflict with no staged id, because it cannot read another subject's item (Q3).")]
    public async Task submit_caller_hitting_another_subjects_item_gets_no_id()
    {
        // Arrange
        _stageOutcome = StageOutcome.ByOther(_fixture.CreateGuid(), Guess());

        // Act
        var result = await Submit(StagingRequest(Submitter("submit")));

        // Assert
        result.Status.Should().Be(SubmitUrlStatus.AlreadyAwaitingReview);
        result.Staged.Should().BeNull();
        result.Message.Should().NotBeNullOrWhiteSpace();
    }

    [Fact(DisplayName =
        "A curator whose link another subject already staged gets that item's id and guess, because a curator can read any staged item (Q3).")]
    public async Task curator_hitting_another_subjects_item_gets_the_id()
    {
        // Arrange
        var stagedId = _fixture.CreateGuid();
        _stageOutcome = StageOutcome.ByOther(stagedId, Guess());

        // Act
        var result = await Submit(StagingRequest(Submitter("curate")));

        // Assert
        result.Status.Should().Be(SubmitUrlStatus.Staged);
        result.Staged!.StagedSubmissionId.Should().Be(stagedId);
    }

    [Fact(DisplayName =
        "A lost staging claim (the stage service's Rejected 'try again' outcome) is not reported as a staged item and writes nothing; it stays the existing rejected disposition for now (Q4).")]
    public async Task a_lost_claim_is_not_reported_as_staged()
    {
        // Arrange
        var message = _fixture.CreateTitle();
        _stageOutcome = StageOutcome.Rejected(message);

        // Act
        var result = await Submit(StagingRequest());

        // Assert
        result.Status.Should().Be(SubmitUrlStatus.Rejected);
        result.Result!.Rejected.Should().BeTrue();
        result.Result.RejectionMessage.Should().Be(message);
        result.Staged.Should().BeNull();
        _submitCalls.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "Enrich, already-exists and removed (the stage service's Immediate outcome) run the identical post-submit tail as the flag-off submit: same status and result, and the episode is indexed.")]
    public async Task an_immediate_outcome_runs_the_same_tail_as_the_flag_off_submit()
    {
        // Arrange
        var immediate = EnrichedResult();
        _stageOutcome = StageOutcome.Immediate(immediate);
        var flagOff = await Submit(new SubmitUrlRequest { Url = SpotifyUrl() });
        _mocker.GetMock<IEpisodeSearchIndexerService>().Invocations.Clear();

        // Act
        var staged = await Submit(StagingRequest());

        // Assert
        staged.Status.Should().Be(flagOff.Status).And.Be(SubmitUrlStatus.Ok);
        staged.Result.Should().Be(immediate);
        staged.Staged.Should().BeNull();
        _mocker.GetMock<IEpisodeSearchIndexerService>()
            .Verify(s => s.IndexEpisode(_episodeId, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact(DisplayName =
        "An Immediate outcome that was refused (rejected or requires a curator) gets the same dispositions as the flag-off submit.")]
    public async Task an_immediate_refusal_maps_like_the_flag_off_submit()
    {
        // Arrange
        _stageOutcome = StageOutcome.Immediate(new SubmitResult(SubmitResultState.None, SubmitResultState.None,
            RequiresCurator: true, ContentKind: SubmitClassification.Film));

        // Act
        var result = await Submit(StagingRequest());

        // Assert
        result.Status.Should().Be(SubmitUrlStatus.RequiresCurator);
        result.Result!.ContentKind.Should().Be(SubmitClassification.Film);
    }

    [Fact(DisplayName =
        "A BBC News page staged with the header is rejected with the flag-off body: rejected, kind NewsReport and the BBC message.")]
    public async Task a_bbc_news_page_is_rejected_like_the_flag_off_submit()
    {
        // Arrange
        _stageOutcome = StageOutcome.Rejected(BbcNewsSubmitRejection.Message, SubmitClassification.NewsReport);

        // Act
        var result = await Submit(StagingRequest());

        // Assert
        result.Status.Should().Be(SubmitUrlStatus.Rejected);
        result.Result.Should().Be(BbcNewsSubmitRejection.Result());
    }

    [Fact(DisplayName =
        "With the flag on and the header on but no subject to attribute the item to, the request is refused (400) and nothing is staged or submitted immediately.")]
    public async Task a_blank_subject_is_refused_never_submitted_immediately()
    {
        // Arrange
        var request = new SubmitUrlRequest { Url = SpotifyUrl(), StageRequested = true, StagingSubmitter = null };

        // Act
        var result = await Submit(request);

        // Assert
        result.Status.Should().Be(SubmitUrlStatus.BadRequest);
        result.Message.Should().NotBeNullOrWhiteSpace();
        _submitCalls.Should().BeEmpty();
        _stageCalls.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "A header-on request carrying language, identity and service-link answers does not apply them at stage time: the stage call gets default choices, because the answers are given at commit (Q2).")]
    public async Task decisions_are_ignored_when_staging()
    {
        // Arrange
        _stageOutcome = StageOutcome.Staged(_fixture.CreateGuid(), Guess());
        var request = StagingRequest(Submitter("curate"));
        request.LanguageDecision = "continue";
        request.IdentityDecision = "select";
        request.SelectedIdentityKey = "tmdb:123";
        request.CanResolveServiceLinkConflict = true;
        request.ServiceLinkConflictDecision = "overwrite";
        request.ServiceLinkConflictEpisodeId = _fixture.CreateGuid();

        // Act
        var result = await Submit(request);

        // Assert
        result.Status.Should().Be(SubmitUrlStatus.Staged);
        var options = _stageCalls.Single().Options;
        options.LanguageChoice.Should().Be(CatalogueLanguageChoice.Unset);
        options.IdentityChoice.Should().Be(CatalogueIdentityChoices.Parse(null));
        options.SelectedIdentityKey.Should().BeNull();
        options.ServiceLinkConflict.Should().Be(ServiceLinkConflictChoice.CreateNew);
        options.ServiceLinkConflictEpisodeId.Should().BeNull();
    }

    [Theory(DisplayName =
        "A cancel answer still short-circuits to cancelled when staging is requested: nothing is staged and nothing is submitted.")]
    [InlineData("language")]
    [InlineData("identity")]
    [InlineData("serviceLink")]
    public async Task cancel_still_short_circuits_when_staging(string which)
    {
        // Arrange
        var request = StagingRequest(Submitter("curate"));
        switch (which)
        {
            case "language":
                request.LanguageDecision = "cancel";
                break;
            case "identity":
                request.IdentityDecision = "cancel";
                break;
            default:
                request.CanResolveServiceLinkConflict = true;
                request.ServiceLinkConflictDecision = "cancel";
                break;
        }

        // Act
        var result = await Submit(request);

        // Assert
        result.Status.Should().Be(SubmitUrlStatus.Cancelled);
        _stageCalls.Should().BeEmpty();
        _submitCalls.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "The pre-submit checks still run before staging: parent and podcast fields together are a 400 and nothing is staged.")]
    public async Task pre_submit_validation_runs_before_staging()
    {
        // Arrange
        var request = StagingRequest();
        request.ParentKind = "NewsOrganisation";
        request.ParentId = _fixture.CreateGuid();
        request.PodcastId = _fixture.CreateGuid();

        // Act
        var result = await Submit(request);

        // Assert
        result.Status.Should().Be(SubmitUrlStatus.BadRequest);
        _stageCalls.Should().BeEmpty();
    }
}
