using Api.Dtos;
using Api.Models;
using Api.Services.Podcasts;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Moq.AutoMock;
using RedditPodcastPoster.EpisodeLookup.Extensions;
using RedditPodcastPoster.Episodes.Extensions;
using RedditPodcastPoster.Episodes.Matching;
using RedditPodcastPoster.Episodes.Merging;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.Models.Episodes;
using RedditPodcastPoster.Models.Podcasts;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using RedditPodcastPoster.PodcastServices.Abstractions.Matching;
using RedditPodcastPoster.PodcastServices.Merging;
using Xunit;

namespace FunctionHost.Tests.Api.Services;

public class PodcastMergePreviewServiceRules
{
    private readonly AutoMocker _mocker = new();
    private readonly DomainTestFixture _fixture = new();
    private readonly Podcast _target;
    private readonly Podcast _source;
    private readonly List<Episode> _targetEpisodes = [];
    private readonly List<Episode> _sourceEpisodes = [];
    private readonly Dictionary<Guid, EpisodeMatchLookup> _matches = new();

    public PodcastMergePreviewServiceRules()
    {
        _target = Podcast("Holy Koolaid");
        _source = Podcast("Holy Koolaid: Religion");
        _mocker.GetMock<IEpisodeRepository>()
            .Setup(x => x.GetByPodcastId(_target.Id))
            .Returns(() => _targetEpisodes.ToAsyncEnumerable());
        _mocker.GetMock<IEpisodeRepository>()
            .Setup(x => x.GetByPodcastId(_source.Id))
            .Returns(() => _sourceEpisodes.ToAsyncEnumerable());
        _mocker.GetMock<IEpisodeMerger>()
            .Setup(x => x.FindMatch(It.IsAny<PodcastBase>(), It.IsAny<Episode>(), It.IsAny<IReadOnlyList<Episode>>()))
            .Returns((Podcast _, Episode incoming, IReadOnlyList<Episode> _) =>
                _matches.GetValueOrDefault(incoming.Id, new EpisodeMatchLookup(null, false)));
    }

    private Podcast Podcast(string name)
    {
        var podcast = _fixture.CreatePodcast(p =>
        {
            p.Id = _fixture.CreateGuid();
            p.Name = name;
            p.Removed = null;
        });
        _mocker.GetMock<IPodcastRepository>().Setup(x => x.GetPodcast(podcast.Id)).ReturnsAsync(podcast);
        return podcast;
    }

    private Episode Stored(List<Episode> list, Podcast podcast, Action<Episode>? configure = null)
    {
        var episode = _fixture.CreateStoredEpisode(podcast, e =>
        {
            e.Removed = false;
            e.Posted = false;
            e.TweetPost = null;
            e.OldTweeted = null;
            e.BlueskyPost = null;
            e.OldBlueskyPosted = null;
            configure?.Invoke(e);
        });
        list.Add(episode);
        return episode;
    }

    private (Episode Source, Episode Target) Matched(Action<Episode>? source = null, Action<Episode>? target = null)
    {
        var sourceEpisode = Stored(_sourceEpisodes, _source, source);
        var targetEpisode = Stored(_targetEpisodes, _target, target);
        _matches[sourceEpisode.Id] = new EpisodeMatchLookup(targetEpisode, false);
        return (sourceEpisode, targetEpisode);
    }

    private Task<PodcastMergePreviewResult> Preview() =>
        _mocker.CreateInstance<PodcastMergePreviewService>()
            .PreviewAsync(_target.Id, _source.Id, CancellationToken.None);

    [Fact(DisplayName =
        "A source episode with no match in the target would move, and one with a match would merge into it, because a merge never drops an episode.")]
    public async Task unmatched_moves_and_matched_merges()
    {
        // Arrange
        var alone = Stored(_sourceEpisodes, _source);
        var (duplicate, kept) = Matched();

        // Act
        var result = await Preview();

        // Assert
        result.Status.Should().Be(PodcastMergePreviewStatus.Ok);
        var rows = result.Preview!.Episodes.ToDictionary(x => x.EpisodeId);
        rows.Should().HaveCount(2);
        rows[alone.Id].Action.Should().Be(PodcastMergeActionDto.Move);
        rows[duplicate.Id].Action.Should().Be(PodcastMergeActionDto.Merge);
        rows[duplicate.Id].TargetEpisodeId.Should().Be(kept.Id);
    }

    [Fact(DisplayName = "A removed source episode is left behind, as move-to-podcast refuses it.")]
    public async Task removed_source_is_left_behind()
    {
        // Arrange
        Stored(_sourceEpisodes, _source, e => e.Removed = true);

        // Act
        var result = await Preview();

        // Assert
        var row = result.Preview!.Episodes.Single();
        row.Action.Should().Be(PodcastMergeActionDto.LeftBehind);
        row.Reason.Should().Be(PodcastMergeReasonDto.Removed);
    }

    [Fact(DisplayName = "A source episode matching several target episodes is a conflict for the admin to resolve.")]
    public async Task several_matches_is_a_conflict()
    {
        // Arrange
        var source = Stored(_sourceEpisodes, _source);
        _matches[source.Id] = new EpisodeMatchLookup(null, true);

        // Act
        var result = await Preview();

        // Assert
        var row = result.Preview!.Episodes.Single();
        row.Action.Should().Be(PodcastMergeActionDto.Conflict);
        row.Reason.Should().Be(PodcastMergeReasonDto.SeveralMatches);
    }

    [Fact(DisplayName =
        "A match that carries a different Spotify id is a conflict, because merging would lose one of the links.")]
    public async Task different_platform_id_is_a_conflict()
    {
        // Arrange
        Matched(
            s => EpisodeServicePresence.SetSpotifyIdentity(s, _fixture.CreateSpotifyId()),
            t => EpisodeServicePresence.SetSpotifyIdentity(t, _fixture.CreateSpotifyId()));

        // Act
        var result = await Preview();

        // Assert
        var row = result.Preview!.Episodes.Single();
        row.Action.Should().Be(PodcastMergeActionDto.Conflict);
        row.Reason.Should().Be(PodcastMergeReasonDto.DifferentSpotifyId);
    }

    private void GivenTheIndexersMerger()
    {
        var services = new ServiceCollection();
        services.AddEpisodesDomain().AddEpisodeLookup();
        var provider = services.BuildServiceProvider();
        _mocker.Use<IEpisodeMerger>(new EpisodeMerger(
            provider.GetRequiredService<IEpisodePlatformMatcher>(),
            provider.GetRequiredService<IEpisodePlatformMerger>(),
            provider.GetRequiredService<IEpisodeMergeCandidateScorer>(),
            NullLogger<EpisodeMerger>.Instance));
    }

    [Theory(DisplayName =
        "The same episode held under two different platform ids is a conflict, although the indexer's matcher " +
        "finds no match, because moving it would leave both copies.")]
    [InlineData(PodcastMergeReasonDto.DifferentSpotifyId)]
    [InlineData(PodcastMergeReasonDto.DifferentAppleId)]
    [InlineData(PodcastMergeReasonDto.DifferentYouTubeId)]
    public async Task look_alike_with_different_ids_is_a_conflict(PodcastMergeReasonDto expected)
    {
        // Arrange
        GivenTheIndexersMerger();
        var title = _fixture.CreateTitle();
        var length = _fixture.CreateDuration();
        var release = DomainTestFixture.UtcAtTime(-30, _fixture.CreateNonMidnightTimeOfDay());
        void Twin(Episode e)
        {
            e.Title = title;
            e.Length = length;
            e.ReleaseUtc = release;
            e.Services = null;
            e.Ids = null;
            switch (expected)
            {
                case PodcastMergeReasonDto.DifferentSpotifyId:
                    var spotifyId = _fixture.CreateSpotifyId();
                    EpisodeServicePresence.SetSpotifyIdentity(e, spotifyId);
                    EpisodeServicePresence.Upsert(e, ServiceKeys.Spotify, _fixture.DefaultSpotifyUrl(spotifyId), null);
                    break;
                case PodcastMergeReasonDto.DifferentAppleId:
                    EpisodeServicePresence.SetAppleIdentity(e, _fixture.CreateAppleId());
                    break;
                default:
                    var youTubeId = _fixture.CreateYouTubeId();
                    EpisodeServicePresence.SetYouTubeIdentity(e, youTubeId);
                    EpisodeServicePresence.Upsert(e, ServiceKeys.YouTube, _fixture.DefaultYouTubeUrl(youTubeId), null);
                    break;
            }
        }

        Stored(_sourceEpisodes, _source, Twin);
        var kept = Stored(_targetEpisodes, _target, Twin);

        // Act
        var result = await Preview();

        // Assert
        var row = result.Preview!.Episodes.Single();
        row.Action.Should().Be(PodcastMergeActionDto.Conflict);
        row.Reason.Should().Be(expected);
        row.TargetEpisodeId.Should().Be(kept.Id);
    }

    /// <summary>One audio episode in the source and the late YouTube uploads of it in the target.</summary>
    private (Episode Audio, Episode[] Uploads) LateUploads(int count)
    {
        GivenTheIndexersMerger();
        var title = $"Episode {_fixture.CreateAppleId() % 900 + 100} - {_fixture.CreateTitle()}";
        var length = _fixture.CreateDuration();
        var release = DomainTestFixture.UtcAtTime(-200, _fixture.CreateNonMidnightTimeOfDay());
        var audio = Stored(_sourceEpisodes, _source, e =>
        {
            e.Title = title;
            e.Length = length;
            e.ReleaseUtc = release;
            e.Services = null;
            e.Ids = null;
            var spotifyId = _fixture.CreateSpotifyId();
            EpisodeServicePresence.SetSpotifyIdentity(e, spotifyId);
            EpisodeServicePresence.Upsert(e, ServiceKeys.Spotify, _fixture.DefaultSpotifyUrl(spotifyId), null);
        });
        var uploads = Enumerable.Range(0, count).Select(i => Stored(_targetEpisodes, _target, e =>
        {
            e.Title = title;
            e.Length = length;
            e.ReleaseUtc = release.AddDays(82 + i);
            e.Services = null;
            e.Ids = null;
            var youTubeId = _fixture.CreateYouTubeId();
            EpisodeServicePresence.SetYouTubeIdentity(e, youTubeId);
            EpisodeServicePresence.Upsert(e, ServiceKeys.YouTube, _fixture.DefaultYouTubeUrl(youTubeId), null);
        })).ToArray();
        return (audio, uploads);
    }

    [Fact(DisplayName =
        "A late YouTube upload held by the target and its audio held by the source are one episode, so which " +
        "podcast is kept does not change what counts as a duplicate (#2068).")]
    public async Task late_upload_held_by_the_target_merges()
    {
        // Arrange
        var (audio, uploads) = LateUploads(1);

        // Act
        var result = await Preview();

        // Assert
        var row = result.Preview!.Episodes.Single();
        row.EpisodeId.Should().Be(audio.Id);
        row.Action.Should().Be(PodcastMergeActionDto.Merge);
        row.TargetEpisodeId.Should().Be(uploads[0].Id);
    }

    [Fact(DisplayName =
        "Source audio that several late uploads in the target match is a conflict for the admin to resolve, not " +
        "merged into the first of them (#2068).")]
    public async Task several_late_uploads_are_a_conflict()
    {
        // Arrange
        LateUploads(2);

        // Act
        var result = await Preview();

        // Assert
        var row = result.Preview!.Episodes.Single();
        row.Action.Should().Be(PodcastMergeActionDto.Conflict);
        row.Reason.Should().Be(PodcastMergeReasonDto.SeveralMatches);
        row.TargetEpisodeId.Should().BeNull();
    }

    [Fact(DisplayName = "A source episode that only shares no title, length or release with the target still moves.")]
    public async Task unrelated_episode_still_moves()
    {
        // Arrange
        GivenTheIndexersMerger();
        Stored(_sourceEpisodes, _source);
        Stored(_targetEpisodes, _target);

        // Act
        var result = await Preview();

        // Assert
        result.Preview!.Episodes.Single().Action.Should().Be(PodcastMergeActionDto.Move);
    }

    [Fact(DisplayName =
        "A match that is removed is a conflict, because merging into it would hide the source episode.")]
    public async Task removed_target_is_a_conflict()
    {
        // Arrange
        Matched(target: t => t.Removed = true);

        // Act
        var result = await Preview();

        // Assert
        result.Preview!.Episodes.Single().Reason.Should().Be(PodcastMergeReasonDto.TargetRemoved);
    }

    [Fact(DisplayName = "Two source episodes matching one target episode are both conflicts.")]
    public async Task two_sources_one_target_conflict()
    {
        // Arrange
        var (_, kept) = Matched();
        var second = Stored(_sourceEpisodes, _source);
        _matches[second.Id] = new EpisodeMatchLookup(kept, false);

        // Act
        var result = await Preview();

        // Assert
        result.Preview!.Episodes.Should().HaveCount(2).And.OnlyContain(x =>
            x.Action == PodcastMergeActionDto.Conflict && x.Reason == PodcastMergeReasonDto.SameTargetAsAnother);
    }

    [Fact(DisplayName =
        "A source episode that would merge into a target another source is in conflict over is itself a conflict, " +
        "so the admin sees both.")]
    public async Task merge_beside_a_conflict_on_the_same_target_is_a_conflict()
    {
        // Arrange
        var (clean, kept) = Matched(target: t => EpisodeServicePresence.SetSpotifyIdentity(t, _fixture.CreateSpotifyId()));
        clean.Ids = null;
        var other = Stored(_sourceEpisodes, _source,
            e => EpisodeServicePresence.SetSpotifyIdentity(e, _fixture.CreateSpotifyId()));
        _matches[other.Id] = new EpisodeMatchLookup(kept, false);

        // Act
        var result = await Preview();

        // Assert
        var rows = result.Preview!.Episodes.ToDictionary(x => x.EpisodeId);
        rows[other.Id].Reason.Should().Be(PodcastMergeReasonDto.DifferentSpotifyId);
        rows[clean.Id].Action.Should().Be(PodcastMergeActionDto.Conflict);
        rows[clean.Id].Reason.Should().Be(PodcastMergeReasonDto.SameTargetAsAnother);
    }

    [Theory(DisplayName =
        "A source episode that was posted to Reddit, X or Bluesky is flagged, because that state has to be carried.")]
    [InlineData(nameof(Episode.Posted))]
    [InlineData(nameof(Episode.OldTweeted))]
    [InlineData(nameof(Episode.TweetPost))]
    [InlineData(nameof(Episode.OldBlueskyPosted))]
    [InlineData(nameof(Episode.BlueskyPost))]
    public async Task post_state_is_flagged(string state)
    {
        // Arrange
        var posted = Stored(_sourceEpisodes, _source, e =>
        {
            switch (state)
            {
                case nameof(Episode.Posted):
                    e.Posted = true;
                    break;
                case nameof(Episode.OldTweeted):
                    e.OldTweeted = true;
                    break;
                case nameof(Episode.TweetPost):
                    e.TweetPost = _fixture.CreateTitle();
                    break;
                case nameof(Episode.OldBlueskyPosted):
                    e.OldBlueskyPosted = true;
                    break;
                default:
                    e.BlueskyPost = _fixture.CreateTitle();
                    break;
            }
        });
        var fresh = Stored(_sourceEpisodes, _source);

        // Act
        var result = await Preview();

        // Assert
        var rows = result.Preview!.Episodes.ToDictionary(x => x.EpisodeId);
        rows[posted.Id].HasPostState.Should().BeTrue();
        rows[fresh.Id].HasPostState.Should().BeFalse();
    }

    [Fact(DisplayName =
        "An episode that only has a reason X posting was skipped is not flagged, because nothing was posted and a " +
        "merge carries nothing for it (#1911).")]
    public async Task skip_reason_alone_is_not_post_state()
    {
        // Arrange
        Stored(_sourceEpisodes, _source, e => e.TweetSkipReason = _fixture.CreateTitle());

        // Act
        var result = await Preview();

        // Assert
        result.Preview!.Episodes.Single().HasPostState.Should().BeFalse();
    }

    [Theory(DisplayName = "A source episode held for approval is left behind, as move-to-podcast refuses it.")]
    [InlineData(ApprovalStatus.AwaitingApproval)]
    [InlineData(ApprovalStatus.Rejected)]
    public async Task held_source_is_left_behind(ApprovalStatus status)
    {
        // Arrange
        Stored(_sourceEpisodes, _source, e => e.ApprovalStatus = status);

        // Act
        var result = await Preview();

        // Assert
        var row = result.Preview!.Episodes.Single();
        row.Action.Should().Be(PodcastMergeActionDto.LeftBehind);
        row.Reason.Should().Be(PodcastMergeReasonDto.HeldForApproval);
    }

    [Theory(DisplayName =
        "A match that is held for approval is a conflict, because merging into it would hide the source episode.")]
    [InlineData(ApprovalStatus.AwaitingApproval)]
    [InlineData(ApprovalStatus.Rejected)]
    public async Task held_target_is_a_conflict(ApprovalStatus status)
    {
        // Arrange
        Matched(target: t => t.ApprovalStatus = status);

        // Act
        var result = await Preview();

        // Assert
        var row = result.Preview!.Episodes.Single();
        row.Action.Should().Be(PodcastMergeActionDto.Conflict);
        row.Reason.Should().Be(PodcastMergeReasonDto.TargetHeldForApproval);
    }

    [Theory(DisplayName =
        "A match found by the merger that carries a different Apple or YouTube id is a conflict, because merging " +
        "would lose one of the links.")]
    [InlineData(PodcastMergeReasonDto.DifferentAppleId)]
    [InlineData(PodcastMergeReasonDto.DifferentYouTubeId)]
    public async Task different_apple_or_youtube_id_on_a_match_is_a_conflict(PodcastMergeReasonDto expected)
    {
        // Arrange
        void Identity(Episode e)
        {
            if (expected == PodcastMergeReasonDto.DifferentAppleId)
            {
                EpisodeServicePresence.SetAppleIdentity(e, _fixture.CreateAppleId());
            }
            else
            {
                EpisodeServicePresence.SetYouTubeIdentity(e, _fixture.CreateYouTubeId());
            }
        }

        Matched(Identity, Identity);

        // Act
        var result = await Preview();

        // Assert
        var row = result.Preview!.Episodes.Single();
        row.Action.Should().Be(PodcastMergeActionDto.Conflict);
        row.Reason.Should().Be(expected);
    }

    [Fact(DisplayName = "Only the podcast settings that differ are listed, with both values.")]
    public async Task differing_settings_are_listed()
    {
        // Arrange
        _source.TitleRegex = "a";
        _target.TitleRegex = "b";
        _source.SpotifyId = _target.SpotifyId;

        // Act
        var result = await Preview();

        // Assert
        var differences = result.Preview!.Differences.ToDictionary(x => x.Field);
        differences["titleRegex"].Source.Should().Be("a");
        differences["titleRegex"].Target.Should().Be("b");
        differences.Should().ContainKey("name").And.NotContainKey("spotifyId");
    }

    [Fact(DisplayName = "A podcast cannot be merged into itself.")]
    public async Task same_podcast_is_refused()
    {
        // Arrange
        var sut = _mocker.CreateInstance<PodcastMergePreviewService>();

        // Act
        var result = await sut.PreviewAsync(_target.Id, _target.Id, CancellationToken.None);

        // Assert
        result.Status.Should().Be(PodcastMergePreviewStatus.BadRequest);
    }

    [Theory(DisplayName = "A removed podcast on either side cannot be merged.")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task removed_podcast_is_refused(bool removeSource)
    {
        // Arrange
        (removeSource ? _source : _target).Removed = true;

        // Act
        var result = await Preview();

        // Assert
        result.Status.Should().Be(PodcastMergePreviewStatus.BadRequest);
    }

    [Fact(DisplayName = "An unknown podcast is not found.")]
    public async Task unknown_podcast_is_not_found()
    {
        // Arrange
        var sut = _mocker.CreateInstance<PodcastMergePreviewService>();

        // Act
        var result = await sut.PreviewAsync(_target.Id, _fixture.CreateGuid(), CancellationToken.None);

        // Assert
        result.Status.Should().Be(PodcastMergePreviewStatus.NotFound);
    }

    [Fact(DisplayName = "A preview writes nothing, because it is a query.")]
    public async Task preview_writes_nothing()
    {
        // Arrange
        Stored(_sourceEpisodes, _source);
        Matched(s => s.OldTweeted = true);

        // Act
        var result = await Preview();

        // Assert
        result.Status.Should().Be(PodcastMergePreviewStatus.Ok);
        _mocker.GetMock<IEpisodeRepository>().Invocations.Should()
            .OnlyContain(x => x.Method.Name == nameof(IEpisodeRepository.GetByPodcastId));
        _mocker.GetMock<IPodcastRepository>().Invocations.Should()
            .OnlyContain(x => x.Method.Name == nameof(IPodcastRepository.GetPodcast));
    }

    [Fact(DisplayName =
        "Every podcast setting is compared, or is named here as not a setting, so an admin sees what a merge would " +
        "lose and a new setting cannot be left out unnoticed (#2036).")]
    public async Task every_setting_is_compared_or_excluded()
    {
        // Arrange: identity, stored indexing state and caches, which a merge does not take from the source.
        string[] notSettings =
        [
            "Id", "FileKey", "ModelType", "Timestamp", "Removed", "IndexRemoved", "Created",
            "SpotifyEpisodesQueryIsExpensive", "SpotifyEpisodeCount", "AppleEpisodeCount",
            "YouTubePlaylistOwnerChannelId", "YouTubePlaylistIdHistory", "YouTubePlaylistQueryIsExpensive",
            "YouTubeChannelSearchForbidden", "YouTubeIndexingHints", "YouTubeNotificationSubscriptionLeaseExpiry",
            "CatalogueParentSameTitleMatching", "Description", "SortName", "LatestReleased", "LastIndexed", "MergedInto"
        ];
        var fixture = new AutoFixture.Fixture();
        var specimens = new AutoFixture.Kernel.SpecimenContext(fixture);
        var settings = typeof(Podcast).GetProperties()
            .Where(x => x.SetMethod is {IsPublic: true} && !notSettings.Contains(x.Name))
            .ToArray();
        var sut = _mocker.CreateInstance<PodcastMergePreviewService>();
        var missed = new List<string>();

        // Act
        foreach (var setting in settings)
        {
            var target = Podcast(_target.Name);
            var source = Podcast(_target.Name);
            _mocker.GetMock<IEpisodeRepository>().Setup(x => x.GetByPodcastId(It.IsAny<Guid>()))
                .Returns(() => Array.Empty<Episode>().ToAsyncEnumerable());
            foreach (var other in settings)
            {
                other.SetValue(target, null);
                other.SetValue(source, null);
            }

            var type = Nullable.GetUnderlyingType(setting.PropertyType) ?? setting.PropertyType;
            setting.SetValue(source, type == typeof(bool)
                ? true
                : type.IsEnum
                    ? Enum.GetValues(type).GetValue(Enum.GetValues(type).Length - 1)
                    : specimens.Resolve(setting.PropertyType));
            var result = await sut.PreviewAsync(target.Id, source.Id, CancellationToken.None);
            if (result.Preview!.Differences.Count == 0)
            {
                missed.Add(setting.Name);
            }
        }

        // Assert
        missed.Should().BeEmpty();
    }
}
