using FluentAssertions;
using Moq;
using Moq.AutoMock;
using Api.Models;
using Api.Services.Discovery;
using RedditPodcastPoster.EntitySearchIndexer.Models;
using RedditPodcastPoster.EntitySearchIndexer.Services;
using RedditPodcastPoster.Episodes.TestSupport.Fakes;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.Models.Discovery;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using RedditPodcastPoster.PodcastServices.Abstractions.Models;
using RedditPodcastPoster.UrlSubmission.Models;
using RedditPodcastPoster.UrlSubmission.Submitters;
using Xunit;
using Podcast = RedditPodcastPoster.Models.Podcasts.Podcast;

namespace FunctionHost.Tests.Api.Services.Discovery;

/// <summary>
/// #1703: an ambiguous shared-channel YouTube video is held for a curator's choice instead of failing the discovery
/// ingest, and the choice is applied by re-submitting that result with the chosen podcast. All ids and names are synthetic.
/// </summary>
public class DiscoveryIdentityHoldRules
{
    private readonly DomainTestFixture _fixture = new();
    private readonly AutoMocker _mocker = new();
    private readonly InMemoryDiscoveryIdentityHoldStore _store = new();
    private readonly Podcast _first;
    private readonly Podcast _second;
    private readonly DiscoveryResult _result;
    private readonly Guid _documentId;
    private readonly List<Guid?> _submittedPodcastIds = [];
    private readonly DiscoveryCurationSubmitService _submitService;
    private DiscoveryIdentityHoldService? _holdService;

    public DiscoveryIdentityHoldRules()
    {
        _first = _fixture.CreatePodcast();
        _second = _fixture.CreatePodcast();
        _documentId = _fixture.CreateGuid();
        _result = new DiscoveryResult
        {
            Id = _fixture.CreateGuid(),
            EpisodeName = _fixture.CreateTitle(),
            ShowName = _fixture.CreateTitle(),
            ImageUrl = new Uri($"https://img.example.test/{_fixture.CreateGuid()}.jpg"),
            YouTubeChannelId = _fixture.CreateYouTubeChannelId(),
            Urls = new DiscoveryResultUrls
            {
                YouTube = new Uri($"https://www.youtube.com/watch?v={_fixture.CreateYouTubeId()}")
            }
        };
        var document = new DiscoveryResultsDocument(DateTime.UtcNow, [_result])
        {
            Id = _documentId,
            SearchSince = "synthetic"
        };
        document.State = DiscoveryResultsDocumentState.Processed;

        _mocker.Use<IDiscoveryIdentityHoldStore>(_store);
        _mocker.Use<TimeProvider>(TimeProvider.System);
        _mocker.GetMock<IPodcastRepository>().Setup(r => r.GetPodcast(_first.Id)).ReturnsAsync(_first);
        _mocker.GetMock<IPodcastRepository>().Setup(r => r.GetPodcast(_second.Id)).ReturnsAsync(_second);
        _mocker.GetMock<IPodcastRepository>()
            .Setup(r => r.GetAllBy(It.IsAny<System.Linq.Expressions.Expression<Func<Podcast, bool>>>()))
            .Returns(ToAsync<Podcast>([]));
        var results = _mocker.GetMock<IDiscoveryResultsService>();
        results.Setup(s => s.TryClaimForProcessing(It.IsAny<Guid[]>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([]);
        results.Setup(s => s.GetDocuments(It.IsAny<IEnumerable<Guid>>())).ReturnsAsync([document]);
        results.Setup(s => s.GetDiscoveryResult(It.IsAny<DiscoverySubmitRequest>())).ReturnsAsync([_result]);
        results.Setup(s => s.UpdateDiscoveryInfoContent()).Returns(Task.CompletedTask);
        _mocker.GetMock<IEpisodeSearchIndexerService>()
            .Setup(s => s.IndexEpisodes(It.IsAny<IEnumerable<Guid>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new EntitySearchIndexerResponse());
        // Ambiguous until the curator has chosen one of the two candidates.
        _mocker.GetMock<IDiscoveryUrlSubmitter>()
            .Setup(s => s.Submit(It.IsAny<DiscoveryResult>(), It.IsAny<IndexingContext>(), It.IsAny<SubmitOptions>()))
            .Returns((DiscoveryResult _, IndexingContext _, SubmitOptions options) =>
            {
                _submittedPodcastIds.Add(options.PodcastId);
                return options.PodcastId is null
                    ? throw new AmbiguousPodcastNameException("youtube-channel:UCshared", [_first.Id, _second.Id])
                    : Task.FromResult(new DiscoverySubmitResult(DiscoverySubmitResultState.CreatedEpisode));
            });
        _mocker.Use<IDiscoveryIdentityHoldRecorder>(_mocker.CreateInstance<DiscoveryIdentityHoldRecorder>());
        _submitService = _mocker.CreateDiscoveryCurationSubmitService();
    }

    private DiscoveryIdentityHoldService HoldService =>
        _holdService ??= CreateHoldService();

    private DiscoveryIdentityHoldService CreateHoldService()
    {
        _mocker.Use<IDiscoveryCurationSubmitService>(_submitService);
        return _mocker.CreateInstance<DiscoveryIdentityHoldService>();
    }

    private Task<DiscoveryCurationSubmitResult> Save() =>
        _submitService.SubmitAsync(
            new DiscoverySubmitRequest { DiscoveryResultsDocumentIds = [_documentId], ResultIds = [_result.Id] },
            CancellationToken.None);

    [Fact(DisplayName =
        "When a discovery video's shared channel is ambiguous, ingest records an open hold with the candidate podcasts and the video's title, thumbnail, channel and report instead of failing the item with an error, because the curator must be able to choose.")]
    public async Task ambiguity_creates_a_hold_with_candidates_instead_of_an_error()
    {
        // Arrange (the ambiguous submit is set up in the constructor)

        // Act
        var outcome = await Save();

        // Assert
        outcome.Status.Should().Be(DiscoveryCurationSubmitStatus.Ok);
        var item = outcome.Outcome!.Results.Single();
        item.Message.Should().Be(DiscoverySubmitItemOutcomeMessages.IdentityHoldOpen);
        item.Message.Should().NotBe(DiscoverySubmitItemOutcomeMessages.Error);
        var hold = await _store.Get(_result.Id);
        hold.Should().NotBeNull();
        hold!.State.Should().Be(DiscoveryIdentityHoldState.Open);
        hold.DiscoveryResultsDocumentId.Should().Be(_documentId);
        hold.Candidates.Select(x => x.PodcastId).Should().BeEquivalentTo([_first.Id, _second.Id]);
        hold.Candidates.Select(x => x.Name).Should().BeEquivalentTo([_first.Name, _second.Name]);
        hold.Title.Should().Be(_result.EpisodeName);
        hold.ThumbnailUrl.Should().Be(_result.ImageUrl);
        hold.ChannelId.Should().Be(_result.YouTubeChannelId);
        hold.ChannelTitle.Should().Be(_result.ShowName);
        hold.VideoUrl.Should().Be(_result.Urls.YouTube);
        hold.VideoId.Should().NotBeNullOrEmpty();
        hold.CreatedUtc.Should().NotBe(default);
        hold.TimeToLiveSeconds.Should().Be(DiscoveryIdentityHold.OpenTimeToLiveSeconds);
    }

    [Fact(DisplayName =
        "When exactly one candidate is among the discovery result's matching podcasts, the hold preselects it, because the result already points at that show.")]
    public async Task one_matching_podcast_is_preselected()
    {
        // Arrange
        _result.MatchingPodcastIds = [_second.Id];

        // Act
        await Save();

        // Assert
        (await _store.Get(_result.Id))!.PreselectedPodcastId.Should().Be(_second.Id);
    }

    [Fact(DisplayName =
        "When exactly one candidate's episode-include title regex matches the video title, the hold preselects it, because no playlist holds the video so the title is the remaining signal.")]
    public async Task one_title_regex_match_is_preselected()
    {
        // Arrange
        _first.EpisodeIncludeTitleRegex = "^NEVERMATCHES$";
        _second.EpisodeIncludeTitleRegex = System.Text.RegularExpressions.Regex.Escape(_result.EpisodeName!);

        // Act
        await Save();

        // Assert
        (await _store.Get(_result.Id))!.PreselectedPodcastId.Should().Be(_second.Id);
    }

    [Fact(DisplayName =
        "When the signals do not single out one candidate (both match, or neither), the hold preselects nothing, because a wrong default is worse than an explicit choice.")]
    public async Task no_obvious_candidate_means_no_preselection()
    {
        // Arrange
        _result.MatchingPodcastIds = [_first.Id, _second.Id];

        // Act
        await Save();

        // Assert
        (await _store.Get(_result.Id))!.PreselectedPodcastId.Should().BeNull();
    }

    [Fact(DisplayName =
        "Ingesting the same ambiguous result again keeps one hold, keeps its creation time, and never reopens a hold the curator already resolved, because a retry must not duplicate or undo the curator's decision.")]
    public async Task recording_is_idempotent_and_never_reopens()
    {
        // Arrange
        await Save();
        var created = (await _store.Get(_result.Id))!.CreatedUtc;

        // Act
        await Save();
        var open = await _store.ListOpen();
        await HoldService.ResolveAsync(_result.Id, _first.Id, CancellationToken.None);
        await Save();

        // Assert
        open.Should().ContainSingle().Which.CreatedUtc.Should().Be(created);
        (await _store.Get(_result.Id))!.State.Should().Be(DiscoveryIdentityHoldState.Resolved);
        (await _store.ListOpen()).Should().BeEmpty();
    }

    [Fact(DisplayName =
        "Resolving a hold re-submits the held result from its report with the chosen podcast id, stamps it accepted, and closes the hold, because the choice must reach ingest and clear the hold only after it.")]
    public async Task resolve_resubmits_with_the_chosen_podcast_and_clears_the_hold()
    {
        // Arrange
        await Save();
        _submittedPodcastIds.Clear();

        // Act
        var result = await HoldService.ResolveAsync(_result.Id, _second.Id, CancellationToken.None);

        // Assert
        result.Status.Should().Be(DiscoveryIdentityHoldCommandStatus.Accepted);
        _submittedPodcastIds.Should().Equal(_second.Id);
        _mocker.GetMock<IDiscoveryResultsService>().Verify(s => s.UpdateResultStates(
            It.Is<Guid[]>(x => x.SequenceEqual(new[] { _documentId })),
            It.Is<Guid[]>(x => x.SequenceEqual(new[] { _result.Id })),
            It.Is<Guid[]>(x => x.Length == 0),
            It.IsNotNull<IReadOnlyList<DiscoverySubmitItemOutcome>>()), Times.Once);
        var hold = (await _store.Get(_result.Id))!;
        hold.State.Should().Be(DiscoveryIdentityHoldState.Resolved);
        hold.ResolvedPodcastId.Should().Be(_second.Id);
        hold.ClosedUtc.Should().NotBeNull();
        hold.TimeToLiveSeconds.Should().Be(DiscoveryIdentityHold.FinishedTimeToLiveSeconds);
        (await HoldService.ListOpenAsync(CancellationToken.None)).Should().BeEmpty();
    }

    [Fact(DisplayName =
        "Resolving a hold twice to the same podcast is accepted the second time without ingesting again, and resolving it to a different podcast is a conflict, because a double click must be harmless and must not rewrite the decision.")]
    public async Task double_resolve_is_idempotent()
    {
        // Arrange
        await Save();
        await HoldService.ResolveAsync(_result.Id, _first.Id, CancellationToken.None);
        _submittedPodcastIds.Clear();

        // Act
        var again = await HoldService.ResolveAsync(_result.Id, _first.Id, CancellationToken.None);
        var other = await HoldService.ResolveAsync(_result.Id, _second.Id, CancellationToken.None);

        // Assert
        again.Status.Should().Be(DiscoveryIdentityHoldCommandStatus.Accepted);
        other.Status.Should().Be(DiscoveryIdentityHoldCommandStatus.Conflict);
        _submittedPodcastIds.Should().BeEmpty();
        (await _store.Get(_result.Id))!.ResolvedPodcastId.Should().Be(_first.Id);
    }

    [Fact(DisplayName =
        "Resolving with a podcast that is not one of the hold's candidates is a bad request and ingests nothing, and an unknown hold is not found, because the choice may only settle the named ambiguity.")]
    public async Task resolve_rejects_non_candidates_and_unknown_holds()
    {
        // Arrange
        await Save();
        _submittedPodcastIds.Clear();

        // Act
        var notCandidate = await HoldService.ResolveAsync(_result.Id, _fixture.CreateGuid(), CancellationToken.None);
        var unknown = await HoldService.ResolveAsync(_fixture.CreateGuid(), _first.Id, CancellationToken.None);

        // Assert
        notCandidate.Status.Should().Be(DiscoveryIdentityHoldCommandStatus.BadRequest);
        unknown.Status.Should().Be(DiscoveryIdentityHoldCommandStatus.NotFound);
        _submittedPodcastIds.Should().BeEmpty();
        (await _store.Get(_result.Id))!.State.Should().Be(DiscoveryIdentityHoldState.Open);
    }

    [Fact(DisplayName =
        "When the re-submit fails, the command fails and the hold stays open for a retry, because a hold is cleared only after the ingest succeeded.")]
    public async Task failed_resubmit_keeps_the_hold_open()
    {
        // Arrange
        await Save();
        _mocker.GetMock<IDiscoveryUrlSubmitter>()
            .Setup(s => s.Submit(It.IsAny<DiscoveryResult>(), It.IsAny<IndexingContext>(), It.IsAny<SubmitOptions>()))
            .ThrowsAsync(new InvalidOperationException("synthetic ingest failure"));

        // Act
        var result = await HoldService.ResolveAsync(_result.Id, _first.Id, CancellationToken.None);

        // Assert
        result.Status.Should().Be(DiscoveryIdentityHoldCommandStatus.Failed);
        (await _store.Get(_result.Id))!.State.Should().Be(DiscoveryIdentityHoldState.Open);
    }

    [Theory(DisplayName =
        "When the re-submit ends in a state that ingested nothing (different podcasts, no urls), the command fails, the hold stays open and the result is not stamped accepted, because only a created, enriched or already-existing outcome may clear a hold.")]
    [InlineData(DiscoverySubmitResultState.DifferentPodcasts)]
    [InlineData(DiscoverySubmitResultState.NoUrls)]
    public async Task non_ingest_states_fail_the_resolve_and_keep_the_hold_open(DiscoverySubmitResultState state)
    {
        // Arrange
        await Save();
        _mocker.GetMock<IDiscoveryUrlSubmitter>()
            .Setup(s => s.Submit(It.IsAny<DiscoveryResult>(), It.IsAny<IndexingContext>(), It.IsAny<SubmitOptions>()))
            .ReturnsAsync(new DiscoverySubmitResult(state));

        // Act
        var result = await HoldService.ResolveAsync(_result.Id, _first.Id, CancellationToken.None);

        // Assert
        result.Status.Should().Be(DiscoveryIdentityHoldCommandStatus.Failed);
        result.Error.Should().Contain(state.ToString());
        (await _store.Get(_result.Id))!.State.Should().Be(DiscoveryIdentityHoldState.Open);
        _mocker.GetMock<IDiscoveryResultsService>().Verify(s => s.UpdateResultStates(
            It.IsAny<Guid[]>(),
            It.Is<Guid[]>(x => x.Contains(_result.Id)),
            It.IsAny<Guid[]>(),
            It.IsAny<IReadOnlyList<DiscoverySubmitItemOutcome>>()), Times.Never);
    }

    [Fact(DisplayName =
        "Dismissing an open hold closes it without ingesting, dismissing again is accepted, and a dismissed hold can no longer be resolved, because dismiss and resolve are exclusive curator decisions.")]
    public async Task dismiss_closes_without_ingesting_and_is_idempotent()
    {
        // Arrange
        await Save();
        _submittedPodcastIds.Clear();

        // Act
        var dismissed = await HoldService.DismissAsync(_result.Id, CancellationToken.None);
        var again = await HoldService.DismissAsync(_result.Id, CancellationToken.None);
        var resolve = await HoldService.ResolveAsync(_result.Id, _first.Id, CancellationToken.None);

        // Assert
        dismissed.Status.Should().Be(DiscoveryIdentityHoldCommandStatus.Accepted);
        again.Status.Should().Be(DiscoveryIdentityHoldCommandStatus.Accepted);
        resolve.Status.Should().Be(DiscoveryIdentityHoldCommandStatus.Conflict);
        _submittedPodcastIds.Should().BeEmpty();
        (await _store.Get(_result.Id))!.State.Should().Be(DiscoveryIdentityHoldState.Dismissed);
    }

    [Fact(DisplayName =
        "The list of open holds is oldest first, and leaves out resolved and dismissed holds, because the Discovery tab badge counts only what still needs a curator.")]
    public async Task list_and_count_include_only_open_holds_oldest_first()
    {
        // Arrange
        var older = new DiscoveryIdentityHold
        {
            Id = _fixture.CreateGuid(), CreatedUtc = DateTime.UtcNow.AddHours(-2),
            Candidates = [new DiscoveryIdentityHoldCandidate { PodcastId = _first.Id }]
        };
        var newer = new DiscoveryIdentityHold { Id = _fixture.CreateGuid(), CreatedUtc = DateTime.UtcNow.AddHours(-1) };
        var closed = new DiscoveryIdentityHold
        {
            Id = _fixture.CreateGuid(), CreatedUtc = DateTime.UtcNow.AddHours(-3), State = DiscoveryIdentityHoldState.Dismissed
        };
        await _store.Save(newer);
        await _store.Save(closed);
        await _store.Save(older);

        // Act
        var open = await HoldService.ListOpenAsync(CancellationToken.None);

        // Assert
        open.Select(x => x.Id).Should().Equal(older.Id, newer.Id);
    }

    private static async IAsyncEnumerable<T> ToAsync<T>(IEnumerable<T> items)
    {
        foreach (var item in items.ToList())
        {
            yield return item;
            await Task.Yield();
        }
    }
}
