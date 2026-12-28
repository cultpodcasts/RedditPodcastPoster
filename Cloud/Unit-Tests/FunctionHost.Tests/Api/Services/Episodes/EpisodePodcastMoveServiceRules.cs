using RedditPodcastPoster.Models.Catalogue;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Moq;
using Moq.AutoMock;
using Api.Models;
using Api.Services.Episodes;
using RedditPodcastPoster.Cloudflare.Models;
using RedditPodcastPoster.EntitySearchIndexer.D1Search;
using RedditPodcastPoster.EntitySearchIndexer.Services;
using RedditPodcastPoster.Episodes.TestSupport.Fakes;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.Models.Episodes;
using RedditPodcastPoster.Models.Podcasts;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using RedditPodcastPoster.Search.Models;
using RedditPodcastPoster.UrlShortening.Extensions;
using RedditPodcastPoster.UrlShortening.Services;
using Xunit;

namespace FunctionHost.Tests.Api.Services.Episodes;

public class EpisodePodcastMoveServiceRules
{
    private readonly DomainTestFixture _fixture = new();
    private readonly AutoMocker _mocker = new();
    private readonly InMemoryPodcastRepository _podcasts = new();
    private readonly InMemoryEpisodeRepository _episodes = new();
    private IReadOnlyList<EpisodeSearchRecord>? _uploadedSearchDocuments;
    private bool _searchUploadSucceeds = true;
    private readonly List<(Guid EpisodeId, string Path)> _redirects = [];
    private Func<WriteResult> _redirectResult = () => new WriteResult(true);

    public EpisodePodcastMoveServiceRules()
    {
        _mocker.Use<IPodcastRepository>(_podcasts);
        _mocker.Use<IEpisodeRepository>(_episodes);
        _mocker.GetMock<IPlayableSearchDocumentSwap>()
            .Setup(s => s.UploadAsync(It.IsAny<IReadOnlyList<EpisodeSearchRecord>>(), It.IsAny<CancellationToken>()))
            .Callback<IReadOnlyList<EpisodeSearchRecord>, CancellationToken>(
                (documents, _) => _uploadedSearchDocuments = documents)
            .ReturnsAsync(() => _searchUploadSucceeds);
        _mocker.GetMock<IShortnerService>()
            .Setup(s => s.Redirect(It.IsAny<PodcastEpisode>(), It.IsAny<string>()))
            .Callback<PodcastEpisode, string>((target, path) => _redirects.Add((target.Episode.Id, path)))
            .ReturnsAsync(() => _redirectResult());
        _mocker.GetMock<ILogger<EpisodePodcastMoveService>>();
    }

    private Task<EpisodePodcastMoveResult> Move(
        Guid sourcePodcastId,
        Guid episodeId,
        Guid? targetPodcastId = null,
        string? targetPodcastName = null) =>
        _mocker.CreateInstance<EpisodePodcastMoveService>().MoveAsync(
            new EpisodePodcastMoveCommand(sourcePodcastId, episodeId, new EpisodePodcastMoveRequest
            {
                TargetPodcastId = targetPodcastId,
                TargetPodcastName = targetPodcastName
            }),
            CancellationToken.None);

    [Fact(DisplayName =
        "Moving an episode to another podcast pushes the moved episode to the D1 search index after the Azure upload, so D1 " +
        "follows the reparent without waiting for the drip (#1707).")]
    public async Task move_pushes_moved_episode_to_d1_after_azure_upload()
    {
        // Arrange
        var source = _fixture.CreatePodcast();
        var target = _fixture.CreatePodcast();
        var episode = _fixture.CreateStoredEpisodeWithYouTubeOnly(source);
        _podcasts.Seed(source, target);
        _episodes.Seed(episode);
        var order = new List<string>();
        IReadOnlyCollection<D1SearchDocument>? pushed = null;
        _mocker.GetMock<IPlayableSearchDocumentSwap>()
            .Setup(s => s.UploadAsync(It.IsAny<IReadOnlyList<EpisodeSearchRecord>>(), It.IsAny<CancellationToken>()))
            .Callback<IReadOnlyList<EpisodeSearchRecord>, CancellationToken>((documents, _) =>
            {
                _uploadedSearchDocuments = documents;
                order.Add("azure");
            })
            .ReturnsAsync(() => _searchUploadSucceeds);
        _mocker.GetMock<ID1SearchSyncClient>()
            .Setup(c => c.UpsertDocuments(It.IsAny<IReadOnlyCollection<D1SearchDocument>>(), It.IsAny<CancellationToken>()))
            .Callback<IReadOnlyCollection<D1SearchDocument>, CancellationToken>((documents, _) =>
            {
                pushed = documents;
                order.Add("d1");
            })
            .ReturnsAsync(D1SearchSyncResult.Empty);

        // Act
        var result = await Move(source.Id, episode.Id, targetPodcastId: target.Id);

        // Assert
        result.Status.Should().Be(EpisodePodcastMoveStatus.Accepted);
        order.Should().Equal("azure", "d1");
        var uploaded = _uploadedSearchDocuments.Should().ContainSingle().Subject;
        var pushedDocument = pushed.Should().ContainSingle().Subject;
        pushedDocument.Id.Should().Be(episode.Id.ToString());
        pushedDocument.Id.Should().Be(uploaded.Id);
        pushedDocument.SeriesName.Should().Be(target.Name.Trim());
    }

    [Fact(DisplayName =
        "A D1 sync failure returned by the client leaves the episode move Accepted, because D1 is a shadow write and the Azure upload already succeeded (#1707).")]
    public async Task d1_failure_result_does_not_change_move_outcome()
    {
        // Arrange
        var source = _fixture.CreatePodcast();
        var target = _fixture.CreatePodcast();
        var episode = _fixture.CreateStoredEpisodeWithYouTubeOnly(source);
        _podcasts.Seed(source, target);
        _episodes.Seed(episode);
        _mocker.GetMock<ID1SearchSyncClient>()
            .Setup(c => c.UpsertDocuments(It.IsAny<IReadOnlyCollection<D1SearchDocument>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new D1SearchSyncResult(0, 0,
                [new D1SearchSyncFailure(episode.Id.ToString(), D1SearchSyncOperation.Upsert, 3, "HTTP 503", DateTime.UtcNow)]));

        // Act
        var result = await Move(source.Id, episode.Id, targetPodcastId: target.Id);

        // Assert
        result.Status.Should().Be(EpisodePodcastMoveStatus.Accepted);
        result.FailureIndexing.Should().BeFalse();
    }

    [Fact(DisplayName =
        "A D1 sync that throws does not change the episode move outcome: the move is still Accepted and the source row is still deleted (#1707).")]
    public async Task d1_exception_does_not_change_move_outcome()
    {
        // Arrange
        var source = _fixture.CreatePodcast();
        var target = _fixture.CreatePodcast();
        var episode = _fixture.CreateStoredEpisodeWithYouTubeOnly(source);
        _podcasts.Seed(source, target);
        _episodes.Seed(episode);
        _mocker.GetMock<ID1SearchSyncClient>()
            .Setup(c => c.UpsertDocuments(It.IsAny<IReadOnlyCollection<D1SearchDocument>>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("d1 unavailable"));

        // Act
        var result = await Move(source.Id, episode.Id, targetPodcastId: target.Id);

        // Assert
        result.Status.Should().Be(EpisodePodcastMoveStatus.Accepted);
        (await _episodes.GetEpisode(source.Id, episode.Id)).Should().BeNull();
    }

    [Fact(DisplayName =
        "When the Azure upload fails the episode move is Failed with FailureIndexing and the D1 sync is not called, because the source row is kept for a re-send (#1707).")]
    public async Task d1_not_called_when_azure_upload_fails()
    {
        // Arrange
        var source = _fixture.CreatePodcast();
        var target = _fixture.CreatePodcast();
        var episode = _fixture.CreateStoredEpisodeWithYouTubeOnly(source);
        _podcasts.Seed(source, target);
        _episodes.Seed(episode);
        _searchUploadSucceeds = false;

        // Act
        var result = await Move(source.Id, episode.Id, targetPodcastId: target.Id);

        // Assert
        result.Status.Should().Be(EpisodePodcastMoveStatus.Failed);
        result.FailureIndexing.Should().BeTrue();
        _mocker.GetMock<ID1SearchSyncClient>()
            .Verify(c => c.UpsertDocuments(It.IsAny<IReadOnlyCollection<D1SearchDocument>>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact(DisplayName =
        "Moving an episode to another podcast saves it under the target partition with the target name, deletes the source row, uploads search, and rewrites the short link.")]
    public async Task move_reparents_episode_and_rewrites_short_link()
    {
        // Arrange
        var source = _fixture.CreatePodcast();
        var target = _fixture.CreatePodcast();
        var episode = _fixture.CreateStoredEpisodeWithYouTubeOnly(source);
        _podcasts.Seed(source, target);
        _episodes.Seed(episode);

        // Act
        var result = await Move(source.Id, episode.Id, targetPodcastId: target.Id);

        // Assert
        result.Status.Should().Be(EpisodePodcastMoveStatus.Accepted);
        result.TargetPodcastId.Should().Be(target.Id);
        result.TargetPodcastName.Should().Be(target.Name);
        result.EpisodeId.Should().Be(episode.Id);
        result.SitePath.Should().Be(CatalogueShortId.PlayablePath(target.Name.Trim(), episode.Id, "Episode"));
        (await _episodes.GetEpisode(source.Id, episode.Id)).Should().BeNull();
        var moved = await _episodes.GetEpisode(target.Id, episode.Id);
        moved.Should().NotBeNull();
        moved!.PodcastId.Should().Be(target.Id);
        moved.PodcastName.Should().Be(target.Name.Trim());
        _uploadedSearchDocuments.Should().ContainSingle()
            .Which.SeriesName.Should().Be(target.Name.Trim());
        _redirects.Should().ContainSingle()
            .Which.Should().Be((episode.Id, result.SitePath));
        (await _podcasts.GetPodcast(source.Id)).Should().NotBeNull();
        (await _podcasts.GetPodcast(target.Id)).Should().NotBeNull();
    }

    [Fact(DisplayName =
        "A move that names the target podcast resolves that show and re-parents the episode, because the Catalogue dialog picks by name.")]
    public async Task move_resolves_target_by_unique_name()
    {
        // Arrange
        var source = _fixture.CreatePodcast();
        var target = _fixture.CreatePodcast();
        var episode = _fixture.CreateStoredEpisodeWithYouTubeOnly(source);
        _podcasts.Seed(source, target);
        _episodes.Seed(episode);

        // Act
        var result = await Move(source.Id, episode.Id, targetPodcastName: target.Name);

        // Assert
        result.Status.Should().Be(EpisodePodcastMoveStatus.Accepted);
        result.TargetPodcastId.Should().Be(target.Id);
        (await _episodes.GetEpisode(target.Id, episode.Id)).Should().NotBeNull();
    }

    [Fact(DisplayName =
        "Moving an episode to the same podcast is BadRequest, because there is nothing to re-parent.")]
    public async Task same_podcast_is_bad_request()
    {
        // Arrange
        var podcast = _fixture.CreatePodcast();
        var episode = _fixture.CreateStoredEpisodeWithYouTubeOnly(podcast);
        _podcasts.Seed(podcast);
        _episodes.Seed(episode);

        // Act
        var result = await Move(podcast.Id, episode.Id, targetPodcastId: podcast.Id);

        // Assert
        result.Status.Should().Be(EpisodePodcastMoveStatus.BadRequest);
        (await _episodes.GetEpisode(podcast.Id, episode.Id)).Should().NotBeNull();
        _redirects.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "Sending both targetPodcastId and targetPodcastName is BadRequest, because the target must be exactly one of them.")]
    public async Task both_target_fields_is_bad_request()
    {
        // Arrange
        var source = _fixture.CreatePodcast();
        var target = _fixture.CreatePodcast();
        var episode = _fixture.CreateStoredEpisodeWithYouTubeOnly(source);
        _podcasts.Seed(source, target);
        _episodes.Seed(episode);

        // Act
        var result = await Move(source.Id, episode.Id, target.Id, target.Name);

        // Assert
        result.Status.Should().Be(EpisodePodcastMoveStatus.BadRequest);
        _redirects.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "When several podcasts share the target name the move is Conflict, so the admin must pick by id.")]
    public async Task ambiguous_target_name_is_conflict()
    {
        // Arrange
        var sharedName = _fixture.CreateTitle();
        var source = _fixture.CreatePodcast();
        var first = _fixture.CreatePodcast(p => p.Name = sharedName);
        var second = _fixture.CreatePodcast(p => p.Name = sharedName);
        var episode = _fixture.CreateStoredEpisodeWithYouTubeOnly(source);
        _podcasts.Seed(source, first, second);
        _episodes.Seed(episode);

        // Act
        var result = await Move(source.Id, episode.Id, targetPodcastName: sharedName);

        // Assert
        result.Status.Should().Be(EpisodePodcastMoveStatus.Conflict);
        (await _episodes.GetEpisode(source.Id, episode.Id)).Should().NotBeNull();
    }

    [Fact(DisplayName =
        "Re-sending after a completed move is Accepted again when the episode is already under the target, so a lost 202 is safe, and the short link is rewritten to heal a prior KV miss.")]
    public async Task resend_after_completed_move_accepts()
    {
        // Arrange
        var source = _fixture.CreatePodcast();
        var target = _fixture.CreatePodcast();
        var episode = _fixture.CreateStoredEpisodeWithYouTubeOnly(source);
        episode.SetPodcastProperties(target);
        _podcasts.Seed(source, target);
        _episodes.Seed(episode);

        // Act
        var result = await Move(source.Id, episode.Id, targetPodcastId: target.Id);

        // Assert
        result.Status.Should().Be(EpisodePodcastMoveStatus.Accepted);
        result.TargetPodcastId.Should().Be(target.Id);
        result.SitePath.Should().NotBeNullOrEmpty();
        _redirects.Should().ContainSingle()
            .Which.Should().Be((episode.Id, result.SitePath!));
        _uploadedSearchDocuments.Should().BeNull();
    }

    [Fact(DisplayName =
        "When the search upload fails the move is Failed with failureIndexing and the short link is not rewritten, so a re-send can resume.")]
    public async Task search_failure_keeps_short_link_and_reports_indexing_failure()
    {
        // Arrange
        var source = _fixture.CreatePodcast();
        var target = _fixture.CreatePodcast();
        var episode = _fixture.CreateStoredEpisodeWithYouTubeOnly(source);
        _podcasts.Seed(source, target);
        _episodes.Seed(episode);
        _searchUploadSucceeds = false;

        // Act
        var result = await Move(source.Id, episode.Id, targetPodcastId: target.Id);

        // Assert
        result.Status.Should().Be(EpisodePodcastMoveStatus.Failed);
        result.FailureIndexing.Should().BeTrue();
        _redirects.Should().BeEmpty();
        (await _episodes.GetEpisode(target.Id, episode.Id)).Should().NotBeNull();
    }

    [Fact(DisplayName =
        "Re-sending after a failed search upload accepts when the episode is already under the target, so a curator can retry safely.")]
    public async Task resend_after_search_failure_accepts_when_under_target()
    {
        // Arrange
        var source = _fixture.CreatePodcast();
        var target = _fixture.CreatePodcast();
        var episode = _fixture.CreateStoredEpisodeWithYouTubeOnly(source);
        _podcasts.Seed(source, target);
        _episodes.Seed(episode);
        _searchUploadSucceeds = false;
        await Move(source.Id, episode.Id, targetPodcastId: target.Id);
        _searchUploadSucceeds = true;
        _uploadedSearchDocuments = null;
        _redirects.Clear();

        // Act
        var result = await Move(source.Id, episode.Id, targetPodcastId: target.Id);

        // Assert
        result.Status.Should().Be(EpisodePodcastMoveStatus.Accepted);
        result.TargetPodcastId.Should().Be(target.Id);
        (await _episodes.GetEpisode(target.Id, episode.Id)).Should().NotBeNull();
    }

    [Fact(DisplayName =
        "A short-link rewrite failure does not fail the move, because Cosmos and search are already updated.")]
    public async Task short_link_failure_still_accepts()
    {
        // Arrange
        var source = _fixture.CreatePodcast();
        var target = _fixture.CreatePodcast();
        var episode = _fixture.CreateStoredEpisodeWithYouTubeOnly(source);
        _podcasts.Seed(source, target);
        _episodes.Seed(episode);
        _redirectResult = () => throw new InvalidOperationException("synthetic KV failure");

        // Act
        var result = await Move(source.Id, episode.Id, targetPodcastId: target.Id);

        // Assert
        result.Status.Should().Be(EpisodePodcastMoveStatus.Accepted);
        (await _episodes.GetEpisode(target.Id, episode.Id)).Should().NotBeNull();
    }

    [Fact(DisplayName =
        "After a short-link rewrite fails on the first move, a re-send with the source row gone still invokes Redirect so the tweeted short link can heal under the new podcast.")]
    public async Task resend_after_short_link_failure_rewrites_short_link()
    {
        // Arrange
        var source = _fixture.CreatePodcast();
        var target = _fixture.CreatePodcast();
        var episode = _fixture.CreateStoredEpisodeWithYouTubeOnly(source);
        _podcasts.Seed(source, target);
        _episodes.Seed(episode);
        _redirectResult = () => throw new InvalidOperationException("synthetic KV failure");
        await Move(source.Id, episode.Id, targetPodcastId: target.Id);
        _redirectResult = () => new WriteResult(true);
        _redirects.Clear();

        // Act
        var result = await Move(source.Id, episode.Id, targetPodcastId: target.Id);

        // Assert
        result.Status.Should().Be(EpisodePodcastMoveStatus.Accepted);
        result.SitePath.Should().NotBeNullOrEmpty();
        _redirects.Should().ContainSingle()
            .Which.Should().Be((episode.Id, result.SitePath!));
        (await _episodes.GetEpisode(source.Id, episode.Id)).Should().BeNull();
        (await _episodes.GetEpisode(target.Id, episode.Id)).Should().NotBeNull();
    }

    [Theory(DisplayName =
        "A held or rejected episode cannot be moved to another podcast, because a split-off stays hidden until a curator approves it, and the source row is unchanged.")]
    [InlineData(ApprovalStatus.AwaitingApproval)]
    [InlineData(ApprovalStatus.Rejected)]
    public async Task held_episode_is_bad_request(ApprovalStatus status)
    {
        // Arrange
        var source = _fixture.CreatePodcast();
        var target = _fixture.CreatePodcast();
        var episode = _fixture.CreateStoredEpisodeWithYouTubeOnly(source);
        episode.ApprovalStatus = status;
        _podcasts.Seed(source, target);
        _episodes.Seed(episode);

        // Act
        var result = await Move(source.Id, episode.Id, targetPodcastId: target.Id);

        // Assert
        result.Status.Should().Be(EpisodePodcastMoveStatus.BadRequest);
        result.Error.Should().Be("An episode held for approval cannot be moved to another podcast");
        _redirects.Should().BeEmpty();
        (await _episodes.GetEpisode(source.Id, episode.Id)).Should().NotBeNull();
        (await _episodes.GetEpisode(target.Id, episode.Id)).Should().BeNull();
    }

    [Fact(DisplayName =
        "A removed episode cannot be moved to another podcast, because removed catalogue items stay put.")]
    public async Task removed_episode_is_bad_request()
    {
        // Arrange
        var source = _fixture.CreatePodcast();
        var target = _fixture.CreatePodcast();
        var episode = _fixture.CreateStoredEpisodeWithYouTubeOnly(source);
        episode.Removed = true;
        _podcasts.Seed(source, target);
        _episodes.Seed(episode);

        // Act
        var result = await Move(source.Id, episode.Id, targetPodcastId: target.Id);

        // Assert
        result.Status.Should().Be(EpisodePodcastMoveStatus.BadRequest);
        _redirects.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "Moving an episode to another podcast takes its audit log to the new row (#2194).")]
    public async Task move_to_podcast_carries_audit_log()
    {
        // Arrange
        var source = _fixture.CreatePodcast();
        var target = _fixture.CreatePodcast();
        var episode = _fixture.CreateStoredEpisodeWithYouTubeOnly(source);
        List<AuditRecord> earlier = [new AuditRecord { At = DateTime.UtcNow.AddDays(-1), Op = "update" }];
        episode.AuditLog = earlier;
        _podcasts.Seed(source, target);
        _episodes.Seed(episode);

        // Act
        await Move(source.Id, episode.Id, targetPodcastId: target.Id);

        // Assert
        var moved = _episodes.GetStored(episode.Id);
        moved.MovedFrom.Should().NotBeNull();
        moved.MovedFrom!.Log.Should().BeEquivalentTo(earlier);
        moved.MovedFrom.FromParentId.Should().Be(source.Id);
    }
}
