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
using RedditPodcastPoster.Models.Services;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using RedditPodcastPoster.Search.Models;
using RedditPodcastPoster.UrlShortening.Services;
using Xunit;

namespace FunctionHost.Tests.Api.Services.Episodes;

/// <summary>
/// RPP #1471: <c>POST episode/{podcastId}/{episodeId}/merge</c> merges duplicate episodes into the target
/// in the same podcast (service links via <c>EpisodeServiceLinks.Move</c>, film-merge failure model).
/// </summary>
public class EpisodeMergeServiceRules
{
    private readonly DomainTestFixture _fixture = new();
    private readonly AutoMocker _mocker = new();
    private readonly InMemoryPodcastRepository _podcasts = new();
    private readonly InMemoryEpisodeRepository _episodes = new();
    private readonly List<IReadOnlyList<EpisodeSearchRecord>> _uploads = [];
    private readonly List<Guid> _searchDeletes = [];
    private readonly List<Guid> _deletedShortLinks = [];
    private bool _searchUploadSucceeds = true;
    private bool _searchDeleteSucceeds = true;

    public EpisodeMergeServiceRules()
    {
        _mocker.Use<IPodcastRepository>(_podcasts);
        _mocker.Use<IEpisodeRepository>(_episodes);
        var search = _mocker.GetMock<IPlayableSearchDocumentSwap>();
        search
            .Setup(s => s.UploadAsync(It.IsAny<IReadOnlyList<EpisodeSearchRecord>>(), It.IsAny<CancellationToken>()))
            .Callback<IReadOnlyList<EpisodeSearchRecord>, CancellationToken>((documents, _) => _uploads.Add(documents))
            .ReturnsAsync(() => _searchUploadSucceeds);
        search
            .Setup(s => s.DeleteAsync(It.IsAny<IReadOnlyList<Guid>>(), It.IsAny<CancellationToken>()))
            .Callback<IReadOnlyList<Guid>, CancellationToken>((ids, _) => _searchDeletes.AddRange(ids))
            .ReturnsAsync(() => _searchDeleteSucceeds);
        _mocker.GetMock<IShortnerService>()
            .Setup(s => s.Delete(It.IsAny<PodcastEpisode>()))
            .Callback<PodcastEpisode>(target => _deletedShortLinks.Add(target.Episode.Id))
            .ReturnsAsync(new DeleteResult(true));
        _mocker.GetMock<ILogger<EpisodeMergeService>>();
    }

    private Task<EpisodeMergeResult> Merge(Guid podcastId, Guid targetId, params Guid[] sourceIds) =>
        _mocker.CreateInstance<EpisodeMergeService>().MergeAsync(
            new EpisodeMergeCommand(podcastId, targetId, new EpisodeMergeRequest { SourceEpisodeIds = sourceIds }),
            CancellationToken.None);

    [Fact(DisplayName =
        "Merging a YouTube-only source into a Spotify-only target in the same podcast moves the YouTube link onto the target, fills subjects the target lacks, upserts the target search document, deletes the source search document and row, deletes the source short link, and keeps the podcast.")]
    public async Task merge_moves_youtube_onto_spotify_target_and_retires_source()
    {
        // Arrange
        var podcast = _fixture.CreatePodcast();
        var target = _fixture.CreateStoredEpisodeWithSpotifyOnly(podcast);
        var sourceSubject = _fixture.CreateTitle(1);
        var source = _fixture.CreateStoredEpisodeWithYouTubeOnly(podcast);
        source.Subjects = [sourceSubject];
        target.Subjects = [];
        _podcasts.Seed(podcast);
        _episodes.Seed(target, source);
        var sourceYouTubeId = EpisodeServicePresence.YouTubeEpisodeId(source);
        var sourceYouTubeUrl = EpisodeServicePresence.TryGetUrl(source, ServiceKeys.YouTube);

        // Act
        var result = await Merge(podcast.Id, target.Id, source.Id);

        // Assert
        result.Status.Should().Be(EpisodeMergeStatus.Accepted);
        result.TargetEpisodeId.Should().Be(target.Id);
        result.MergedSourceEpisodeIds.Should().Equal(source.Id);
        var stored = _episodes.GetStored(target.Id);
        EpisodeServicePresence.YouTubeEpisodeId(stored).Should().Be(sourceYouTubeId);
        EpisodeServicePresence.TryGetUrl(stored, ServiceKeys.YouTube).Should().Be(sourceYouTubeUrl);
        EpisodeServicePresence.SpotifyEpisodeId(stored).Should().NotBeNull();
        stored.Subjects.Should().Contain(sourceSubject);
        _uploads.Should().ContainSingle().Which.Should().ContainSingle().Which.Id.Should().Be(target.Id.ToString());
        _searchDeletes.Should().Equal(source.Id);
        (await _episodes.GetEpisode(podcast.Id, source.Id)).Should().BeNull();
        (await _podcasts.GetPodcast(podcast.Id)).Should().NotBeNull();
        _deletedShortLinks.Should().Equal(source.Id);
    }

    [Fact(DisplayName =
        "Merging episodes deletes each merged-away episode's D1 document and upserts the surviving episode's, because a hard-deleted episode leaves the change feed no signal and its D1 row would otherwise outlive it until the weekly reconcile (#1885).")]
    public async Task merge_deletes_source_d1_documents_and_upserts_the_survivor()
    {
        // Arrange
        var podcast = _fixture.CreatePodcast();
        var target = _fixture.CreateStoredEpisodeWithSpotifyOnly(podcast);
        var source = _fixture.CreateStoredEpisodeWithYouTubeOnly(podcast);
        _podcasts.Seed(podcast);
        _episodes.Seed(target, source);
        var upserted = new List<D1SearchDocument>();
        var deleted = new List<string>();
        _mocker.GetMock<ID1SearchSyncClient>()
            .Setup(c => c.UpsertDocuments(It.IsAny<IReadOnlyCollection<D1SearchDocument>>(), It.IsAny<CancellationToken>()))
            .Callback<IReadOnlyCollection<D1SearchDocument>, CancellationToken>((docs, _) => upserted.AddRange(docs))
            .ReturnsAsync(D1SearchSyncResult.Empty);
        _mocker.GetMock<ID1SearchSyncClient>()
            .Setup(c => c.DeleteDocuments(It.IsAny<IReadOnlyCollection<string>>(), It.IsAny<CancellationToken>()))
            .Callback<IReadOnlyCollection<string>, CancellationToken>((ids, _) => deleted.AddRange(ids))
            .ReturnsAsync(D1SearchSyncResult.Empty);

        // Act
        var result = await Merge(podcast.Id, target.Id, source.Id);

        // Assert
        result.Status.Should().Be(EpisodeMergeStatus.Accepted);
        deleted.Should().ContainSingle().Which.Should().Be(source.Id.ToString());
        upserted.Should().ContainSingle().Which.Id.Should().Be(target.Id.ToString());
    }

    [Theory(DisplayName =
        "A D1 sync failure (a failed result or a thrown exception) does not fail an episode merge: it stays Accepted and the source row is still deleted (#1885).")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task d1_failure_does_not_fail_the_merge(bool throws)
    {
        // Arrange
        var podcast = _fixture.CreatePodcast();
        var target = _fixture.CreateStoredEpisodeWithSpotifyOnly(podcast);
        var source = _fixture.CreateStoredEpisodeWithYouTubeOnly(podcast);
        _podcasts.Seed(podcast);
        _episodes.Seed(target, source);
        var failed = new D1SearchSyncResult(0, 0,
            [new D1SearchSyncFailure(source.Id.ToString(), D1SearchSyncOperation.Delete, 1, "HTTP 503", DateTime.UtcNow)]);
        var client = _mocker.GetMock<ID1SearchSyncClient>();
        var upsert = client.Setup(c => c.UpsertDocuments(
            It.IsAny<IReadOnlyCollection<D1SearchDocument>>(), It.IsAny<CancellationToken>()));
        var delete = client.Setup(c => c.DeleteDocuments(
            It.IsAny<IReadOnlyCollection<string>>(), It.IsAny<CancellationToken>()));
        if (throws)
        {
            upsert.ThrowsAsync(new HttpRequestException("D1 unreachable"));
            delete.ThrowsAsync(new HttpRequestException("D1 unreachable"));
        }
        else
        {
            upsert.ReturnsAsync(failed);
            delete.ReturnsAsync(failed);
        }

        // Act
        var result = await Merge(podcast.Id, target.Id, source.Id);

        // Assert
        result.Status.Should().Be(EpisodeMergeStatus.Accepted);
        result.MergedSourceEpisodeIds.Should().Equal(source.Id);
        (await _episodes.GetEpisode(podcast.Id, source.Id)).Should().BeNull();
    }

    [Fact(DisplayName =
        "Merging when the target already has a different Spotify link is a 409 naming the service and writes nothing.")]
    public async Task merge_with_different_spotify_link_conflicts_and_writes_nothing()
    {
        // Arrange
        var podcast = _fixture.CreatePodcast();
        var target = _fixture.CreateStoredEpisodeWithSpotifyOnly(podcast);
        var source = _fixture.CreateStoredEpisodeWithSpotifyOnly(podcast);
        _podcasts.Seed(podcast);
        _episodes.Seed(target, source);
        var targetSpotifyId = EpisodeServicePresence.SpotifyEpisodeId(target);

        // Act
        var result = await Merge(podcast.Id, target.Id, source.Id);

        // Assert
        result.Status.Should().Be(EpisodeMergeStatus.Conflict);
        result.TargetEpisodeId.Should().Be(target.Id);
        result.Error.Should().Contain(ServiceKeys.Spotify);
        _episodes.SavedEpisodes.Should().BeEmpty();
        _uploads.Should().BeEmpty();
        _searchDeletes.Should().BeEmpty();
        (await _episodes.GetEpisode(podcast.Id, source.Id)).Should().NotBeNull();
        EpisodeServicePresence.SpotifyEpisodeId(_episodes.GetStored(target.Id)).Should().Be(targetSpotifyId);
    }

    [Fact(DisplayName =
        "Merging an exact duplicate (same Spotify id on both) clears the redundant source and retires it without changing the target's Spotify id.")]
    public async Task merge_of_identical_spotify_link_retires_source()
    {
        // Arrange
        var podcast = _fixture.CreatePodcast();
        var spotifyId = _fixture.CreateSpotifyId();
        var target = _fixture.BuildEpisode()
            .WithPodcast(podcast)
            .WithSpotify(spotifyId, _fixture.DefaultSpotifyUrl(spotifyId))
            .Create();
        var source = _fixture.BuildEpisode()
            .WithPodcast(podcast)
            .WithSpotify(spotifyId, _fixture.DefaultSpotifyUrl(spotifyId))
            .Create();
        _podcasts.Seed(podcast);
        _episodes.Seed(target, source);

        // Act
        var result = await Merge(podcast.Id, target.Id, source.Id);

        // Assert
        result.Status.Should().Be(EpisodeMergeStatus.Accepted);
        EpisodeServicePresence.SpotifyEpisodeId(_episodes.GetStored(target.Id)).Should().Be(spotifyId);
        (await _episodes.GetEpisode(podcast.Id, source.Id)).Should().BeNull();
        _deletedShortLinks.Should().Equal(source.Id);
    }

    [Fact(DisplayName =
        "Merging fills a blank Spotify image on the target from the source when both hold the same Spotify id.")]
    public async Task merge_fills_blank_target_image_from_source()
    {
        // Arrange
        var podcast = _fixture.CreatePodcast();
        var spotifyId = _fixture.CreateSpotifyId();
        var image = _fixture.DefaultSpotifyImage(spotifyId);
        var target = _fixture.BuildEpisode()
            .WithPodcast(podcast)
            .WithSpotify(spotifyId, _fixture.DefaultSpotifyUrl(spotifyId))
            .Create();
        var source = _fixture.BuildEpisode()
            .WithPodcast(podcast)
            .WithSpotify(spotifyId, _fixture.DefaultSpotifyUrl(spotifyId))
            .WithSpotifyImage(image)
            .Create();
        _podcasts.Seed(podcast);
        _episodes.Seed(target, source);

        // Act
        var result = await Merge(podcast.Id, target.Id, source.Id);

        // Assert
        result.Status.Should().Be(EpisodeMergeStatus.Accepted);
        EpisodeServicePresence.TryGetImage(_episodes.GetStored(target.Id), ServiceKeys.Spotify).Should().Be(image);
    }

    [Fact(DisplayName =
        "Merging adds the source's subjects the target lacks, but not ones the curator removed from the target.")]
    public async Task merge_adds_missing_subjects_but_not_removed_ones()
    {
        // Arrange
        var podcast = _fixture.CreatePodcast();
        var kept = _fixture.CreateTitle(1);
        var removed = _fixture.CreateTitleNotContainedIn(kept);
        var fresh = _fixture.CreateTitleNotContainedIn(kept + " " + removed);
        var target = _fixture.CreateStoredEpisodeWithSpotifyOnly(podcast);
        target.Subjects = [kept];
        target.RemovedSubjects = [removed];
        var source = _fixture.CreateStoredEpisodeWithYouTubeOnly(podcast);
        source.Subjects = [kept, removed, fresh];
        _podcasts.Seed(podcast);
        _episodes.Seed(target, source);

        // Act
        var result = await Merge(podcast.Id, target.Id, source.Id);

        // Assert
        result.Status.Should().Be(EpisodeMergeStatus.Accepted);
        _episodes.GetStored(target.Id).Subjects.Should().BeEquivalentTo([kept, fresh]);
    }

    [Fact(DisplayName =
        "When source search documents cannot be deleted the merge stops with failureIndexing and keeps the source rows without claiming them merged, and a re-send then finishes without leaving the source.")]
    public async Task merge_search_delete_failure_keeps_sources_and_resend_resumes()
    {
        // Arrange
        var podcast = _fixture.CreatePodcast();
        var target = _fixture.CreateStoredEpisodeWithSpotifyOnly(podcast);
        var source = _fixture.CreateStoredEpisodeWithYouTubeOnly(podcast);
        _podcasts.Seed(podcast);
        _episodes.Seed(target, source);
        _searchDeleteSucceeds = false;

        // Act
        var first = await Merge(podcast.Id, target.Id, source.Id);

        // Assert (after failed search delete, before resume)
        first.Status.Should().Be(EpisodeMergeStatus.Failed);
        first.FailureIndexing.Should().BeTrue();
        first.MergedSourceEpisodeIds.Should().BeNullOrEmpty();
        (await _episodes.GetEpisode(podcast.Id, source.Id)).Should().NotBeNull();
        _deletedShortLinks.Should().BeEmpty();

        // Act (resume)
        _searchDeleteSucceeds = true;
        var second = await Merge(podcast.Id, target.Id, source.Id);

        // Assert
        second.Status.Should().Be(EpisodeMergeStatus.Accepted);
        second.MergedSourceEpisodeIds.Should().Equal(source.Id);
        (await _episodes.GetEpisode(podcast.Id, source.Id)).Should().BeNull();
    }

    [Fact(DisplayName =
        "When the target search document cannot be upserted the merge stops with failureIndexing and keeps the source rows without claiming them merged, and a re-send then finishes without leaving the source.")]
    public async Task merge_search_upsert_failure_keeps_sources_and_resend_resumes()
    {
        // Arrange
        var podcast = _fixture.CreatePodcast();
        var target = _fixture.CreateStoredEpisodeWithSpotifyOnly(podcast);
        var source = _fixture.CreateStoredEpisodeWithYouTubeOnly(podcast);
        _podcasts.Seed(podcast);
        _episodes.Seed(target, source);
        _searchUploadSucceeds = false;

        // Act
        var first = await Merge(podcast.Id, target.Id, source.Id);

        // Assert (after failed search upsert, before resume)
        first.Status.Should().Be(EpisodeMergeStatus.Failed);
        first.FailureIndexing.Should().BeTrue();
        first.MergedSourceEpisodeIds.Should().BeNullOrEmpty();
        (await _episodes.GetEpisode(podcast.Id, source.Id)).Should().NotBeNull();
        _searchDeletes.Should().BeEmpty();
        _deletedShortLinks.Should().BeEmpty();

        // Act (resume)
        _searchUploadSucceeds = true;
        var second = await Merge(podcast.Id, target.Id, source.Id);

        // Assert
        second.Status.Should().Be(EpisodeMergeStatus.Accepted);
        second.MergedSourceEpisodeIds.Should().Equal(source.Id);
        (await _episodes.GetEpisode(podcast.Id, source.Id)).Should().BeNull();
    }

    [Fact(DisplayName =
        "Merge refuses an empty source list (400), a missing source (404), a removed target or source (400), and a held target or source (400), writing nothing.")]
    public async Task merge_refuses_bad_inputs()
    {
        // Arrange
        var podcast = _fixture.CreatePodcast();
        var target = _fixture.CreateStoredEpisodeWithSpotifyOnly(podcast);
        var source = _fixture.CreateStoredEpisodeWithYouTubeOnly(podcast);
        var removedTarget = _fixture.CreateStoredEpisodeWithSpotifyOnly(podcast);
        removedTarget.Removed = true;
        var removedSource = _fixture.CreateStoredEpisodeWithYouTubeOnly(podcast);
        removedSource.Removed = true;
        var heldSource = _fixture.CreateStoredEpisodeWithYouTubeOnly(podcast);
        heldSource.ApprovalStatus = ApprovalStatus.AwaitingApproval;
        var heldTarget = _fixture.CreateStoredEpisodeWithSpotifyOnly(podcast);
        heldTarget.ApprovalStatus = ApprovalStatus.AwaitingApproval;
        _podcasts.Seed(podcast);
        _episodes.Seed(target, source, removedTarget, removedSource, heldSource, heldTarget);

        // Act
        var empty = await Merge(podcast.Id, target.Id);
        var missing = await Merge(podcast.Id, target.Id, _fixture.CreateGuid());
        var removedT = await Merge(podcast.Id, removedTarget.Id, source.Id);
        var removedS = await Merge(podcast.Id, target.Id, removedSource.Id);
        var held = await Merge(podcast.Id, target.Id, heldSource.Id);
        var heldT = await Merge(podcast.Id, heldTarget.Id, source.Id);

        // Assert
        empty.Status.Should().Be(EpisodeMergeStatus.BadRequest);
        missing.Status.Should().Be(EpisodeMergeStatus.NotFound);
        removedT.Status.Should().Be(EpisodeMergeStatus.BadRequest);
        removedS.Status.Should().Be(EpisodeMergeStatus.BadRequest);
        held.Status.Should().Be(EpisodeMergeStatus.BadRequest);
        heldT.Status.Should().Be(EpisodeMergeStatus.BadRequest);
        _uploads.Should().BeEmpty();
        (await _episodes.GetEpisode(podcast.Id, source.Id)).Should().NotBeNull();
    }

    [Fact(DisplayName =
        "Merging two sources where the second conflicts with a link the first would move onto the target is a 409 and writes nothing, leaving both sources and the target's original links.")]
    public async Task merge_multi_source_accumulated_link_conflict_writes_nothing()
    {
        // Arrange
        var podcast = _fixture.CreatePodcast();
        var target = _fixture.CreateStoredEpisodeWithSpotifyOnly(podcast);
        var firstYouTube = _fixture.CreateStoredEpisodeWithYouTubeOnly(podcast);
        var secondYouTube = _fixture.CreateStoredEpisodeWithYouTubeOnly(podcast);
        _podcasts.Seed(podcast);
        _episodes.Seed(target, firstYouTube, secondYouTube);
        var targetSpotifyId = EpisodeServicePresence.SpotifyEpisodeId(target);
        var firstYouTubeId = EpisodeServicePresence.YouTubeEpisodeId(firstYouTube);

        // Act
        var result = await Merge(podcast.Id, target.Id, firstYouTube.Id, secondYouTube.Id);

        // Assert
        result.Status.Should().Be(EpisodeMergeStatus.Conflict);
        result.Error.Should().Contain(ServiceKeys.YouTube);
        _episodes.SavedEpisodes.Should().BeEmpty();
        _uploads.Should().BeEmpty();
        (await _episodes.GetEpisode(podcast.Id, firstYouTube.Id)).Should().NotBeNull();
        (await _episodes.GetEpisode(podcast.Id, secondYouTube.Id)).Should().NotBeNull();
        var storedTarget = _episodes.GetStored(target.Id);
        EpisodeServicePresence.SpotifyEpisodeId(storedTarget).Should().Be(targetSpotifyId);
        EpisodeServicePresence.YouTubeEpisodeId(storedTarget).Should().BeNull();
        EpisodeServicePresence.YouTubeEpisodeId(_episodes.GetStored(firstYouTube.Id)).Should().Be(firstYouTubeId);
    }

    [Fact(DisplayName =
        "Merging two sources into one target moves both platforms' links onto the target and retires both sources.")]
    public async Task merge_multiple_sources_onto_target()
    {
        // Arrange
        var podcast = _fixture.CreatePodcast();
        var target = _fixture.CreateStoredEpisodeWithSpotifyOnly(podcast);
        var youTubeSource = _fixture.CreateStoredEpisodeWithYouTubeOnly(podcast);
        var appleId = _fixture.CreateAppleId();
        var appleSource = _fixture.BuildEpisode()
            .WithPodcast(podcast)
            .WithApple(appleId, _fixture.DefaultAppleUrl(appleId))
            .Create();
        _podcasts.Seed(podcast);
        _episodes.Seed(target, youTubeSource, appleSource);
        var youTubeId = EpisodeServicePresence.YouTubeEpisodeId(youTubeSource);

        // Act
        var result = await Merge(podcast.Id, target.Id, youTubeSource.Id, appleSource.Id);

        // Assert
        result.Status.Should().Be(EpisodeMergeStatus.Accepted);
        result.MergedSourceEpisodeIds.Should().BeEquivalentTo([youTubeSource.Id, appleSource.Id]);
        var stored = _episodes.GetStored(target.Id);
        EpisodeServicePresence.YouTubeEpisodeId(stored).Should().Be(youTubeId);
        EpisodeServicePresence.AppleEpisodeId(stored).Should().Be(appleId);
        EpisodeServicePresence.SpotifyEpisodeId(stored).Should().NotBeNull();
        (await _episodes.GetEpisode(podcast.Id, youTubeSource.Id)).Should().BeNull();
        (await _episodes.GetEpisode(podcast.Id, appleSource.Id)).Should().BeNull();
        _deletedShortLinks.Should().BeEquivalentTo([youTubeSource.Id, appleSource.Id]);
    }

    [Fact(DisplayName =
        "Merging a tweeted and Bluesky-posted source into an unposted target gives the surviving target the posted flag, tweet id and Bluesky post in its one write, so the merged episode is not posted again (#1898).")]
    public async Task merge_carries_the_sources_post_state_onto_the_target()
    {
        // Arrange
        var podcast = _fixture.CreatePodcast();
        var target = _fixture.CreateStoredEpisodeWithSpotifyOnly(podcast);
        var source = _fixture.CreateStoredEpisodeWithYouTubeOnly(podcast);
        source.Posted = true;
        source.TweetPost = _fixture.CreateTitle();
        source.BlueskyPost = _fixture.CreateTitle();
        _podcasts.Seed(podcast);
        _episodes.Seed(target, source);

        // Act
        var result = await Merge(podcast.Id, target.Id, source.Id);

        // Assert
        result.Status.Should().Be(EpisodeMergeStatus.Accepted);
        var stored = _episodes.GetStored(target.Id);
        stored.Posted.Should().BeTrue();
        stored.TweetPost.Should().Be(source.TweetPost);
        stored.BlueskyPost.Should().Be(source.BlueskyPost);
        stored.Tweeted.Should().BeTrue();
        stored.BlueskyPosted.Should().BeTrue();
    }

    [Fact(DisplayName =
        "Merging never overwrites the target's own tweet id and Bluesky post, and an unposted source carries nothing onto an unposted target (#1898).")]
    public async Task merge_keeps_the_targets_own_state_and_carries_nothing_when_unposted()
    {
        // Arrange
        var podcast = _fixture.CreatePodcast();
        var target = _fixture.CreateStoredEpisodeWithSpotifyOnly(podcast);
        target.TweetPost = _fixture.CreateTitle();
        target.BlueskyPost = _fixture.CreateTitle();
        var source = _fixture.CreateStoredEpisodeWithYouTubeOnly(podcast);
        source.TweetPost = _fixture.CreateTitle();
        source.BlueskyPost = _fixture.CreateTitle();
        var plainTarget = _fixture.CreateStoredEpisodeWithSpotifyOnly(podcast);
        var plainSource = _fixture.CreateStoredEpisodeWithYouTubeOnly(podcast);
        _podcasts.Seed(podcast);
        _episodes.Seed(target, source, plainTarget, plainSource);

        // Act
        await Merge(podcast.Id, target.Id, source.Id);
        await Merge(podcast.Id, plainTarget.Id, plainSource.Id);

        // Assert
        _episodes.GetStored(target.Id).TweetPost.Should().Be(target.TweetPost);
        _episodes.GetStored(target.Id).BlueskyPost.Should().Be(target.BlueskyPost);
        var plain = _episodes.GetStored(plainTarget.Id);
        plain.Posted.Should().BeFalse();
        plain.Tweeted.Should().BeFalse();
        plain.BlueskyPosted.Should().BeFalse();
    }
}
