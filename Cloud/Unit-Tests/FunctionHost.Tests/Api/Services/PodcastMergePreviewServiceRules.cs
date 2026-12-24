using Api.Dtos;
using Api.Models;
using Api.Services.Podcasts;
using FluentAssertions;
using Moq;
using Moq.AutoMock;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.Models.Episodes;
using RedditPodcastPoster.Models.Podcasts;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using RedditPodcastPoster.PodcastServices.Abstractions.Matching;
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
            .Setup(x => x.FindMatch(It.IsAny<Podcast>(), It.IsAny<Episode>(), It.IsAny<IReadOnlyList<Episode>>()))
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

    [Fact(DisplayName = "A source episode that was posted or tweeted is flagged, because that state has to be carried.")]
    public async Task post_state_is_flagged()
    {
        // Arrange
        var posted = Stored(_sourceEpisodes, _source, e => e.OldTweeted = true);
        var fresh = Stored(_sourceEpisodes, _source);

        // Act
        var result = await Preview();

        // Assert
        var rows = result.Preview!.Episodes.ToDictionary(x => x.EpisodeId);
        rows[posted.Id].HasPostState.Should().BeTrue();
        rows[fresh.Id].HasPostState.Should().BeFalse();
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
}
