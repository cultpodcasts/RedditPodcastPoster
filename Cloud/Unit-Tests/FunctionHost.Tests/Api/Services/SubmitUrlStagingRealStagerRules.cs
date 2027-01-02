using System.Linq.Expressions;
using FluentAssertions;
using Microsoft.Extensions.Options;
using Moq;
using Moq.AutoMock;
using Api.Models;
using Api.Services.SubmitUrl;
using RedditPodcastPoster.EntitySearchIndexer.Services;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.Models.ContentKinds;
using RedditPodcastPoster.Models.News;
using RedditPodcastPoster.Models.Podcasts;
using RedditPodcastPoster.Models.StagedSubmissions;
using RedditPodcastPoster.Models.TvShows;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using RedditPodcastPoster.PodcastServices.Abstractions.Models;
using RedditPodcastPoster.UrlSubmission.Categorisation;
using RedditPodcastPoster.UrlSubmission.Models;
using RedditPodcastPoster.UrlSubmission.Planning;
using RedditPodcastPoster.UrlSubmission.Services;
using RedditPodcastPoster.UrlSubmission.Staging;
using RedditPodcastPoster.UrlSubmission.Submitters;
using Xunit;
using Service = RedditPodcastPoster.Models.Podcasts.Service;

namespace FunctionHost.Tests.Api.Services;

/// <summary>
/// The header-on path through the real <see cref="StagedSubmissionService"/> and the real <see cref="SubmitUrlService"/>,
/// with an in-memory staged store (#1813): no matcher is re-implemented in the host.
/// </summary>
public class SubmitUrlStagingRealStagerRules
{
    private readonly DomainTestFixture _fixture = new();
    private readonly AutoMocker _mocker = new();
    private readonly List<StagedSubmission> _store = [];
    private readonly List<SubmitOptions> _submitCalls = [];

    public SubmitUrlStagingRealStagerRules()
    {
        _mocker.GetMock<IUrlCategoriser>()
            .Setup(x => x.Categorise(It.IsAny<Podcast?>(), It.IsAny<Uri>(), It.IsAny<IndexingContext>(),
                It.IsAny<bool>(), It.IsAny<NonPodcastServiceItemMetaData?>(), It.IsAny<bool>()))
            .ReturnsAsync(new CategorisedItem(null, null, null, null, null, null, null, Service.Other));
        _mocker.GetMock<IEpisodeUrlRouter>()
            .Setup(x => x.RouteByOwner(It.IsAny<Uri>(), It.IsAny<IndexingContext>()))
            .ReturnsAsync(new EpisodeUrlRoute(null, null, null));
        _mocker.GetMock<IStagedSubmissionClaimStore>()
            .Setup(x => x.TryClaim(It.IsAny<IReadOnlyCollection<string>>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);
        _mocker.GetMock<IStagedSubmissionRepository>()
            .Setup(x => x.Save(It.IsAny<StagedSubmission>()))
            .Callback<StagedSubmission>(x =>
            {
                x.ETag = _fixture.CreateTitle();
                _store.Add(x);
            })
            .Returns(Task.CompletedTask);
        _mocker.GetMock<IStagedSubmissionRepository>()
            .Setup(x => x.TryReplace(It.IsAny<StagedSubmission>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => _fixture.CreateTitle());
        _mocker.GetMock<IStagedSubmissionRepository>()
            .Setup(x => x.GetActiveByNormalisedUrl(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns((string url, CancellationToken _) =>
                AsyncItems(_store
                    .Where(x => x.NormalisedUrls.Contains(url) && x.State != StagedSubmissionState.Discarded)
                    .ToArray()));
        _mocker.GetMock<IPodcastRepository>()
            .Setup(x => x.GetAllBy(It.IsAny<Expression<Func<Podcast, bool>>>()))
            .Returns(AsyncItems<Podcast>());
        _mocker.GetMock<ITvShowRepository>()
            .Setup(x => x.GetAllBy(It.IsAny<Expression<Func<TvShow, bool>>>()))
            .Returns(AsyncItems<TvShow>());
        _mocker.GetMock<INewsOrganisationRepository>()
            .Setup(x => x.GetAllBy(It.IsAny<Expression<Func<NewsOrganisation, bool>>>()))
            .Returns(AsyncItems<NewsOrganisation>());
        _mocker.GetMock<IUrlSubmitter>()
            .Setup(x => x.Submit(It.IsAny<Uri>(), It.IsAny<IndexingContext>(), It.IsAny<SubmitOptions>()))
            .Callback<Uri, IndexingContext, SubmitOptions>((_, _, options) => _submitCalls.Add(options))
            .ReturnsAsync(() => new SubmitResult(
                SubmitResultState.None,
                SubmitResultState.None,
                Plan: SubmitPlan.Of(new SubmitPlanSaveEpisode(
                    new RedditPodcastPoster.Models.Episodes.Episode { Id = _fixture.CreateGuid(), Title = _fixture.CreateTitle() }))));
        _mocker.Use<IOptions<SubmitStagingOptions>>(Options.Create(new SubmitStagingOptions { Enabled = true }));
        var stager = _mocker.CreateInstance<StagedSubmissionService>();
        _mocker.Use<IStagedSubmissionService>(stager);
    }

    private static StagedSubmissionSubmitter Submitter(string subject, string permission) =>
        new() { Subject = subject, Permission = permission };

    private Task<SubmitUrlResult> Submit(Uri url, StagedSubmissionSubmitter submitter) =>
        _mocker.CreateInstance<SubmitUrlService>().SubmitAsync(
            new SubmitUrlRequest { Url = url, StageRequested = true, StagingSubmitter = submitter },
            CancellationToken.None);

    [Fact(DisplayName =
        "A new Spotify episode link submitted with the header stages through the real stage service: one staged document is saved, only a plan-only submit runs, nothing is indexed, and the guess is Episode Medium for an unrecognised owner (#1813).")]
    public async Task a_new_link_stages_and_writes_no_catalogue_row()
    {
        // Arrange
        var url = new Uri($"https://open.spotify.com/episode/{_fixture.CreateYouTubeId()}");

        // Act
        var result = await Submit(url, Submitter(_fixture.CreateTitle(), "submit"));

        // Assert
        result.Status.Should().Be(SubmitUrlStatus.Staged);
        var saved = _store.Should().ContainSingle().Subject;
        result.Staged!.StagedSubmissionId.Should().Be(saved.Id);
        result.Staged.Guess!.Kind.Should().Be(ContentKind.Episode);
        result.Staged.Guess.Confidence.Should().Be(StagedSubmissionConfidence.Medium);
        saved.State.Should().Be(StagedSubmissionState.Staged);
        saved.Submitter.Permission.Should().Be("submit");
        _submitCalls.Should().ContainSingle().Which.PlanOnly.Should().BeTrue();
        _mocker.GetMock<IEpisodeSearchIndexerService>().VerifyNoOtherCalls();
    }

    [Fact(DisplayName =
        "A repeat submit by the same subject gets the same staged id and stages nothing new; another submit-only subject is told it is already awaiting review, while its submitter is unchanged (#1813, Q3).")]
    public async Task duplicates_follow_the_owner_rules()
    {
        // Arrange
        var url = new Uri($"https://open.spotify.com/episode/{_fixture.CreateYouTubeId()}");
        var subject = _fixture.CreateTitle();
        var first = await Submit(url, Submitter(subject, "submit"));

        // Act
        var repeat = await Submit(url, Submitter(subject, "submit"));
        var other = await Submit(url, Submitter(_fixture.CreateTitle(), "submit"));

        // Assert
        _store.Should().ContainSingle();
        repeat.Status.Should().Be(SubmitUrlStatus.Staged);
        repeat.Staged!.StagedSubmissionId.Should().Be(first.Staged!.StagedSubmissionId);
        other.Status.Should().Be(SubmitUrlStatus.AlreadyAwaitingReview);
        other.Staged.Should().BeNull();
    }

    [Theory(DisplayName =
        "A full curator's submit with the header of a link already waiting wins, whoever staged it: a new item is staged as theirs and the waiting one is closed (#2339).")]
    [InlineData("curate:supervised", true, StagedSubmissionState.Staged)]
    [InlineData("curate:supervised", true, StagedSubmissionState.AwaitingSupervisorReview)]
    [InlineData("submit", false, StagedSubmissionState.Staged)]
    [InlineData("curate", false, StagedSubmissionState.Staged)]
    public async Task curator_submit_supersedes_a_waiting_item(
        string permission, bool supervised, StagedSubmissionState state)
    {
        // Arrange
        var url = new Uri($"https://open.spotify.com/episode/{_fixture.CreateYouTubeId()}");
        var other = Submitter(_fixture.CreateTitle(), permission);
        other.Supervised = supervised;
        await Submit(url, other);
        var waiting = _store.Single();
        waiting.State = state;
        var curator = _fixture.CreateTitle();

        // Act
        var result = await Submit(url, Submitter(curator, "curate"));

        // Assert
        result.Status.Should().Be(SubmitUrlStatus.Staged);
        var theirs = _store.Should().HaveCount(2).And.Subject.Last();
        result.Staged!.StagedSubmissionId.Should().Be(theirs.Id);
        theirs.Submitter.Subject.Should().Be(curator);
        theirs.Submitter.Supervised.Should().BeFalse();
        waiting.State.Should().Be(StagedSubmissionState.Discarded);
        waiting.DiscardedBy.Should().Be(curator);
        waiting.DiscardReason.Should().Be(StagedSubmissionService.SupersededReason);
    }

    [Fact(DisplayName =
        "A waiting item that is already being added (Committing) is not superseded: the curator gets it back and it is left alone (#2339).")]
    public async Task committing_item_is_not_superseded()
    {
        // Arrange
        var url = new Uri($"https://open.spotify.com/episode/{_fixture.CreateYouTubeId()}");
        await Submit(url, Submitter(_fixture.CreateTitle(), "submit"));
        var waiting = _store.Single();
        waiting.State = StagedSubmissionState.Committing;

        // Act
        var result = await Submit(url, Submitter(_fixture.CreateTitle(), "curate"));

        // Assert
        result.Staged!.StagedSubmissionId.Should().Be(waiting.Id);
        _store.Should().ContainSingle();
        waiting.State.Should().Be(StagedSubmissionState.Committing);
    }

    [Fact(DisplayName =
        "A supervised curator submitting a link someone else has waiting changes nothing (#2339).")]
    public async Task supervised_curator_does_not_supersede()
    {
        // Arrange
        var url = new Uri($"https://open.spotify.com/episode/{_fixture.CreateYouTubeId()}");
        await Submit(url, Submitter(_fixture.CreateTitle(), "submit"));
        var agent = Submitter(_fixture.CreateTitle(), "curate:supervised");
        agent.Supervised = true;

        // Act
        var result = await Submit(url, agent);

        // Assert
        result.Status.Should().Be(SubmitUrlStatus.AlreadyAwaitingReview);
        _store.Should().ContainSingle().Which.State.Should().Be(StagedSubmissionState.Staged);
    }

    [Theory(DisplayName =
        "A full curator's submit without the header that adds the link closes the item waiting for it; one that adds nothing leaves it (#2339).")]
    [InlineData(true, StagedSubmissionState.Discarded)]
    [InlineData(false, StagedSubmissionState.Staged)]
    public async Task curator_direct_submit_closes_the_waiting_item(bool adds, StagedSubmissionState expected)
    {
        // Arrange
        var url = new Uri($"https://open.spotify.com/episode/{_fixture.CreateYouTubeId()}");
        var agent = Submitter(_fixture.CreateTitle(), "curate:supervised");
        agent.Supervised = true;
        await Submit(url, agent);
        _mocker.GetMock<IUrlSubmitter>()
            .Setup(x => x.Submit(It.IsAny<Uri>(), It.IsAny<IndexingContext>(), It.IsAny<SubmitOptions>()))
            .ReturnsAsync(new SubmitResult(
                SubmitResultState.None, SubmitResultState.None,
                PlayableId: adds ? _fixture.CreateGuid() : null));

        // Act
        await _mocker.CreateInstance<SubmitUrlService>().SubmitAsync(
            new SubmitUrlRequest { Url = url, SupersedingCurator = _fixture.CreateTitle() }, CancellationToken.None);

        // Assert
        _store.Should().ContainSingle().Which.State.Should().Be(expected);
    }

    private static readonly Uri OtherPlatform = new("https://www.youtube.com/watch?v=abcdefghijk");

    private static StagedSubmissionSubmitter Agent(string subject)
    {
        var agent = Submitter(subject, "curate:supervised");
        agent.Supervised = true;
        return agent;
    }

    private Task<StageOutcome> StagePick(IReadOnlyList<Uri> urls, bool stageOnly) =>
        _mocker.Get<IStagedSubmissionService>().StageDiscovery(
            _fixture.CreateGuid(), urls, Agent(_fixture.CreateTitle()), new IndexingContext(),
            new SubmitOptions(null, true, StageOnly: stageOnly));

    private Uri SpotifyLink() => new($"https://open.spotify.com/episode/{_fixture.CreateYouTubeId()}");

    private void AddsImmediately() =>
        _mocker.GetMock<IUrlSubmitter>()
            .Setup(x => x.Submit(It.IsAny<Uri>(), It.IsAny<IndexingContext>(), It.IsAny<SubmitOptions>()))
            .ReturnsAsync(new SubmitResult(
                SubmitResultState.None, SubmitResultState.None, PlayableId: _fixture.CreateGuid()));

    [Theory(DisplayName =
        "A curator's header submit of a URL that is not the first of a supervised Discovery pick replaces the pick, carrying its other links and notes, submitted URL first (#2339).")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task header_submit_replaces_a_discovery_pick_and_carries_its_links(bool stageOnly)
    {
        // Arrange
        var url = SpotifyLink();
        await StagePick([OtherPlatform, url], stageOnly);
        var pick = _store.Single();
        pick.Source.Should().Be(StagedSubmissionSource.Discovery);
        pick.SupervisorCreates.Should().Be(stageOnly ? true : null);
        pick.SubmitterNotes = new StagedSubmitterNotes { SubmissionNote = _fixture.CreateTitle() };

        // Act
        var result = await Submit(url, Submitter(_fixture.CreateTitle(), "curate"));

        // Assert
        var theirs = _store.Should().HaveCount(2).And.Subject.Last();
        result.Staged!.StagedSubmissionId.Should().Be(theirs.Id);
        theirs.NormalisedUrls.Should().Equal(pick.NormalisedUrls.Reverse());
        theirs.SubmitterNotes.Should().BeSameAs(pick.SubmitterNotes);
        theirs.SupervisorCreates.Should().BeNull();
        pick.State.Should().Be(StagedSubmissionState.Discarded);
    }

    [Theory(DisplayName =
        "A curator's submit that adds the link, without the header or with a header submit that runs immediately, closes a supervised Discovery pick (#2339).")]
    [InlineData(false, true)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(true, false)]
    public async Task an_adding_submit_closes_a_discovery_pick(bool header, bool stageOnly)
    {
        // Arrange
        var url = SpotifyLink();
        await StagePick([OtherPlatform, url], stageOnly);
        AddsImmediately();
        var curator = _fixture.CreateTitle();

        // Act
        await _mocker.CreateInstance<SubmitUrlService>().SubmitAsync(
            new SubmitUrlRequest
            {
                Url = url,
                StageRequested = header,
                StagingSubmitter = header ? Submitter(curator, "curate") : null,
                SupersedingCurator = curator
            },
            CancellationToken.None);

        // Assert
        _store.Should().ContainSingle().Which.State.Should().Be(StagedSubmissionState.Discarded);
    }

    [Fact(DisplayName =
        "A curator's own waiting item is closed when their submit without the header adds the link (#2339).")]
    public async Task direct_submit_closes_the_curators_own_item()
    {
        // Arrange
        var url = SpotifyLink();
        var curator = _fixture.CreateTitle();
        await Submit(url, Submitter(curator, "curate"));
        AddsImmediately();

        // Act
        await _mocker.CreateInstance<SubmitUrlService>().SubmitAsync(
            new SubmitUrlRequest { Url = url, SupersedingCurator = curator }, CancellationToken.None);

        // Assert
        _store.Should().ContainSingle().Which.State.Should().Be(StagedSubmissionState.Discarded);
    }

    [Fact(DisplayName = "When saving the curator's new item fails, the waiting item stays waiting (#2339).")]
    public async Task failed_save_leaves_the_waiting_item()
    {
        // Arrange
        var url = SpotifyLink();
        await Submit(url, Agent(_fixture.CreateTitle()));
        _mocker.GetMock<IStagedSubmissionRepository>()
            .Setup(x => x.Save(It.IsAny<StagedSubmission>()))
            .ThrowsAsync(new InvalidOperationException(_fixture.CreateTitle()));

        // Act
        var result = await Submit(url, Submitter(_fixture.CreateTitle(), "curate"));

        // Assert
        result.Status.Should().NotBe(SubmitUrlStatus.Staged);
        _store.Should().ContainSingle().Which.State.Should().Be(StagedSubmissionState.Staged);
    }

    [Theory(DisplayName = "When closing the waiting item fails, the curator's submit still stands (#2339).")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task failed_close_does_not_undo_the_submit(bool header)
    {
        // Arrange
        var url = SpotifyLink();
        await Submit(url, Agent(_fixture.CreateTitle()));
        _mocker.GetMock<IStagedSubmissionRepository>()
            .Setup(x => x.TryReplace(It.IsAny<StagedSubmission>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException(_fixture.CreateTitle()));
        if (!header)
        {
            AddsImmediately();
        }

        var curator = _fixture.CreateTitle();

        // Act
        var result = await _mocker.CreateInstance<SubmitUrlService>().SubmitAsync(
            new SubmitUrlRequest
            {
                Url = url,
                StageRequested = header,
                StagingSubmitter = header ? Submitter(curator, "curate") : null,
                SupersedingCurator = curator
            },
            CancellationToken.None);

        // Assert
        result.Status.Should().Be(header ? SubmitUrlStatus.Staged : SubmitUrlStatus.Ok);
    }

    [Fact(DisplayName =
        "A waiting item that changed while being closed is read again and closed (#2339).")]
    public async Task changed_item_is_read_again_and_closed()
    {
        // Arrange
        var url = SpotifyLink();
        await Submit(url, Agent(_fixture.CreateTitle()));
        var waiting = _store.Single();
        _mocker.GetMock<IStagedSubmissionRepository>()
            .Setup(x => x.GetById(waiting.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(() =>
            {
                waiting.State = StagedSubmissionState.Staged;
                return waiting;
            });
        _mocker.GetMock<IStagedSubmissionRepository>()
            .SetupSequence(x => x.TryReplace(waiting, It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string?)null)
            .ReturnsAsync(_fixture.CreateTitle());

        // Act
        await Submit(url, Submitter(_fixture.CreateTitle(), "curate"));

        // Assert
        waiting.State.Should().Be(StagedSubmissionState.Discarded);
        _mocker.GetMock<IStagedSubmissionRepository>().Verify(
            x => x.TryReplace(waiting, It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Exactly(2));
    }

    [Fact(DisplayName = "An agent's Discovery pick never closes a waiting item (#2339).")]
    public async Task agent_pick_never_supersedes()
    {
        // Arrange
        var url = SpotifyLink();
        await Submit(url, Submitter(_fixture.CreateTitle(), "submit"));

        // Act
        var outcome = await StagePick([url], stageOnly: true);

        // Assert
        outcome.Kind.Should().Be(StageOutcomeKind.StagedByOther);
        _store.Should().ContainSingle().Which.State.Should().Be(StagedSubmissionState.Staged);
    }

    private static async IAsyncEnumerable<T> AsyncItems<T>(params T[] items)
    {
        foreach (var item in items)
        {
            yield return item;
        }

        await Task.CompletedTask;
    }
}
