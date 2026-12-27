using System.Linq.Expressions;
using FluentAssertions;
using Moq;
using Moq.AutoMock;
using Api.Models;
using Api.Services.Discovery;
using RedditPodcastPoster.EntitySearchIndexer.Models;
using RedditPodcastPoster.EntitySearchIndexer.Services;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.Models.Discovery;
using RedditPodcastPoster.Models.StagedSubmissions;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using RedditPodcastPoster.PodcastServices.Abstractions.Models;
using RedditPodcastPoster.Search.Models;
using RedditPodcastPoster.UrlSubmission.Models;
using RedditPodcastPoster.UrlSubmission.Services;
using RedditPodcastPoster.UrlSubmission.Staging;
using Xunit;
using Episode = RedditPodcastPoster.Models.Episodes.Episode;
using Podcast = RedditPodcastPoster.Models.Podcasts.Podcast;

namespace FunctionHost.Tests.Api.Services.Discovery;

/// <summary>
/// #1821 (follow-up of #1803): with <c>submitStaging</c> on, the discovery Immediate branch reports the same item
/// message vocabulary (<see cref="DiscoverySubmitResultState"/> names, as documented in docs/discovery-curation-api.md)
/// and the same refusal handling as the flag-off ingest. All ids and names are synthetic.
/// </summary>
public class DiscoveryImmediateVocabularyRules
{
    private readonly DomainTestFixture _fixture = new();
    private readonly AutoMocker _mocker = new();
    private IReadOnlyList<DiscoveryResult> _results = [];
    private readonly List<Guid> _indexedEpisodeIds = [];
    private readonly List<EpisodeSearchRecord> _uploaded = [];
    private SubmitOptions? _stagedWithOptions;

    public DiscoveryImmediateVocabularyRules()
    {
        _mocker.GetMock<IDiscoveryResultsService>()
            .Setup(s => s.TryClaimForProcessing(It.IsAny<Guid[]>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([]);
        _mocker.GetMock<IDiscoveryResultsService>()
            .Setup(s => s.GetDiscoveryResult(It.IsAny<DiscoverySubmitRequest>()))
            .ReturnsAsync(() => _results);
        _mocker.GetMock<IEpisodeSearchIndexerService>()
            .Setup(s => s.IndexEpisodes(It.IsAny<IEnumerable<Guid>>(), It.IsAny<CancellationToken>()))
            .Callback((IEnumerable<Guid> ids, CancellationToken _) => _indexedEpisodeIds.AddRange(ids))
            .ReturnsAsync(new EntitySearchIndexerResponse());
        _mocker.GetMock<IPlayableSearchDocumentSwap>()
            .Setup(s => s.UploadAsync(It.IsAny<IReadOnlyList<EpisodeSearchRecord>>(), It.IsAny<CancellationToken>()))
            .Callback((IReadOnlyList<EpisodeSearchRecord> docs, CancellationToken _) => _uploaded.AddRange(docs))
            .ReturnsAsync(true);
        _mocker.GetMock<IPodcastRepository>()
            .Setup(r => r.GetAllBy(It.IsAny<Expression<Func<Podcast, bool>>>()))
            .Returns(Items<Podcast>());
        _mocker.GetMock<IEpisodeRepository>()
            .Setup(r => r.GetAllBy(It.IsAny<Expression<Func<Episode, bool>>>()))
            .Returns(Items<Episode>());
    }

    private static async IAsyncEnumerable<T> Items<T>(params T[] items)
    {
        foreach (var item in items)
        {
            yield return item;
        }

        await Task.CompletedTask;
    }

    private DiscoverySubmitRequest ArrangeOneResult()
    {
        var result = new DiscoveryResult
        {
            Id = _fixture.CreateGuid(),
            Urls = new DiscoveryResultUrls { Spotify = new Uri("https://open.spotify.com/episode/synthetic1") }
        };
        _results = [result];
        return new DiscoverySubmitRequest
        {
            DiscoveryResultsDocumentIds = [_fixture.CreateGuid()],
            ResultIds = [result.Id],
            StagingSubmitter = new StagedSubmissionSubmitter { Subject = "synthetic|curator", Permission = "curate" }
        };
    }

    private void StageReturnsImmediate(SubmitResult immediate) =>
        _mocker.GetMock<IStagedSubmissionService>()
            .Setup(s => s.StageDiscovery(It.IsAny<Guid>(), It.IsAny<IReadOnlyList<Uri>>(),
                It.IsAny<StagedSubmissionSubmitter>(), It.IsAny<IndexingContext>(), It.IsAny<SubmitOptions>(),
                It.IsAny<CancellationToken>()))
            .Callback((Guid _, IReadOnlyList<Uri> _, StagedSubmissionSubmitter _, IndexingContext _,
                SubmitOptions options, CancellationToken _) => _stagedWithOptions = options)
            .ReturnsAsync(StageOutcome.Immediate(immediate));

    private async Task<DiscoverySubmitItemOutcome> SubmitImmediate(SubmitResult immediate, bool expectErrors = false)
    {
        var request = ArrangeOneResult();
        StageReturnsImmediate(immediate);
        var sut = _mocker.CreateDiscoveryCurationSubmitService(staging: true);

        var result = await sut.SubmitAsync(request, CancellationToken.None);

        result.Outcome!.ErrorsOccurred.Should().Be(expectErrors);
        return result.Outcome.Results.Should().ContainSingle().Subject;
    }

    [Theory(DisplayName =
        "With submitStaging on, an Immediate discovery result reports the DiscoverySubmitResultState name the flag-off ingest reports for the same podcast and episode outcome (CreatedEpisode, EnrichedEpisode, EpisodeAlreadyExists, ...), not the raw SubmitResultState name.")]
    [InlineData(SubmitResultState.Created, SubmitResultState.None, nameof(DiscoverySubmitResultState.CreatedEpisode))]
    [InlineData(SubmitResultState.Enriched, SubmitResultState.None, nameof(DiscoverySubmitResultState.EnrichedEpisode))]
    [InlineData(SubmitResultState.EpisodeAlreadyExists, SubmitResultState.None,
        nameof(DiscoverySubmitResultState.EpisodeAlreadyExists))]
    [InlineData(SubmitResultState.Enriched, SubmitResultState.Enriched,
        nameof(DiscoverySubmitResultState.EnrichedPodcastAndEpisode))]
    [InlineData(SubmitResultState.Created, SubmitResultState.Enriched,
        nameof(DiscoverySubmitResultState.EnrichedPodcastAndCreatedEpisode))]
    [InlineData(SubmitResultState.None, SubmitResultState.Enriched, nameof(DiscoverySubmitResultState.EnrichedPodcast))]
    public async Task immediate_message_uses_the_flag_off_vocabulary(
        SubmitResultState episodeResult, SubmitResultState podcastResult, string expectedMessage)
    {
        // Arrange
        var podcast = _fixture.CreatePodcast();
        var episode = _fixture.CreateStoredEpisode(podcast);

        // Act
        var outcome = await SubmitImmediate(new SubmitResult(episodeResult, podcastResult, Episode: episode));

        // Assert
        outcome.Message.Should().Be(expectedMessage);
        outcome.Error.Should().BeNull();
    }

    [Theory(DisplayName =
        "With submitStaging on, an Immediate discovery result the submit refused (rejected URL, needs a curator, redirect-source name) is an Error outcome that records no episode, as the flag-off ingest does, and is not stamped as accepted.")]
    [InlineData("rejected")]
    [InlineData("curator")]
    [InlineData("redirect")]
    public async Task immediate_refusal_is_an_error_outcome(string refusal)
    {
        // Arrange
        var none = new SubmitResult(SubmitResultState.None, SubmitResultState.None);
        var immediate = refusal switch
        {
            "rejected" => none with { Rejected = true, RejectionMessage = "Synthetic rejection." },
            "curator" => none with { RequiresCurator = true },
            _ => none with
            {
                Rejected = true,
                NameRedirectRefusal = new CatalogueNameRedirectRefusal(CatalogueParentNameOutcome.Blocked,
                    "Synthetic redirect refusal.")
            }
        };

        // Act
        var outcome = await SubmitImmediate(immediate, expectErrors: true);

        // Assert
        outcome.Message.Should().Be(DiscoverySubmitItemOutcomeMessages.Error);
        outcome.Error.Should().NotBeNullOrWhiteSpace();
        outcome.EpisodeId.Should().BeNull();
        outcome.PodcastId.Should().BeNull();
        _indexedEpisodeIds.Should().BeEmpty();
        _uploaded.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "With submitStaging on, an Immediate discovery result held on a service-link conflict is an Error outcome (nothing was written), never a success named after the raw state.")]
    public async Task immediate_service_link_conflict_hold_is_an_error_outcome()
    {
        // Arrange
        var hold = new SubmitResult(SubmitResultState.None, SubmitResultState.None,
            ServiceLinkConflict: new ServiceLinkConflictHold(_fixture.CreateGuid(), "Synthetic", DateTime.UtcNow, []));

        // Act
        var held = await SubmitImmediate(hold, expectErrors: true);

        // Assert
        held.Message.Should().Be(DiscoverySubmitItemOutcomeMessages.Error);
        held.Error.Should().NotBeNullOrWhiteSpace();
    }

    [Fact(DisplayName =
        "With submitStaging on, an Immediate discovery result whose podcast was removed is an Error outcome, as the flag-off ingest does (the adaptor has no state for it).")]
    public async Task immediate_podcast_removed_is_an_error_outcome()
    {
        // Act
        var outcome = await SubmitImmediate(
            new SubmitResult(SubmitResultState.None, SubmitResultState.PodcastRemoved), expectErrors: true);

        // Assert
        outcome.Message.Should().Be(DiscoverySubmitItemOutcomeMessages.Error);
        outcome.Error.Should().NotBeNullOrWhiteSpace();
    }

    [Fact(DisplayName =
        "A discovery submit never asks for a service-link conflict hold or an overwrite (it keeps the CreateNew default), so a persisting Immediate submit cannot return a ServiceLinkConflict hold or a SplitOffEpisode from discovery.")]
    public async Task discovery_submit_never_prompts_or_overwrites_service_links()
    {
        // Arrange
        var podcast = _fixture.CreatePodcast();
        var episode = _fixture.CreateStoredEpisode(podcast);

        // Act
        await SubmitImmediate(new SubmitResult(SubmitResultState.Enriched, SubmitResultState.None, Episode: episode));

        // Assert
        _stagedWithOptions.Should().NotBeNull();
        _stagedWithOptions!.ServiceLinkConflict.Should().Be(ServiceLinkConflictChoice.CreateNew);
        _stagedWithOptions.ServiceLinkConflictEpisodeId.Should().BeNull();
    }
}
