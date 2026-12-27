using Api.Dtos.Extensions;
using Api.Models;
using Api.Services.Podcasts;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Moq.AutoMock;
using RedditPodcastPoster.Episodes.TestSupport.Fakes;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.Models.Episodes;
using RedditPodcastPoster.Models.Podcasts;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using Xunit;

namespace FunctionHost.Tests.BusinessRules.Podcasts;

public class PodcastBbcSoundsEvidenceRules
{
    private readonly DomainTestFixture _fixture = new();
    private readonly AutoMocker _mocker = new();
    private readonly InMemoryEpisodeRepository _episodes = new();
    private readonly InMemoryPodcastRepository _podcasts = new();

    public PodcastBbcSoundsEvidenceRules()
    {
        _mocker.Use<IEpisodeRepository>(_episodes);
        _mocker.Use<IPodcastRepository>(_podcasts);
        _mocker.Use(NullLogger<PodcastGetService>.Instance);
    }

    [Fact(DisplayName =
        "When a podcast has an episode with services.bbcSounds, then GET maps hasBbcSoundsEpisode true " +
        "so the curator UI can offer brand-PID URL lookup (website #734).")]
    public async Task get_sets_has_bbc_sounds_episode_when_sounds_link_exists()
    {
        // Arrange
        var podcast = _fixture.CreatePodcast();
        await _podcasts.Save(podcast);
        var episode = _fixture.CreateStoredEpisode(podcast);
        EpisodeServicePresence.Upsert(
            episode,
            StreamingService.BbcSounds,
            _fixture.Create<Uri>(),
            null);
        await _episodes.Save(episode);
        var sut = _mocker.CreateInstance<PodcastGetService>();

        // Act
        var result = await sut.GetAsync(new PodcastGetRequest(podcast.Id), CancellationToken.None);

        // Assert
        result.Status.Should().Be(PodcastGetStatus.Found);
        result.HasBbcSoundsEpisode.Should().BeTrue();
        podcast.ToDto(result.HasBbcSoundsEpisode).HasBbcSoundsEpisode.Should().BeTrue();
    }

    [Fact(DisplayName =
        "When a podcast has only a legacy services.bbc link, then GET maps hasBbcSoundsEpisode true, " +
        "because pre-catalog BBC URLs still count as Sounds evidence.")]
    public async Task get_sets_has_bbc_sounds_episode_for_legacy_bbc_key()
    {
        // Arrange
        var podcast = _fixture.CreatePodcast();
        await _podcasts.Save(podcast);
        var episode = _fixture.CreateStoredEpisode(podcast);
        EpisodeServicePresence.Upsert(
            episode,
            "bbc",
            _fixture.Create<Uri>(),
            null);
        await _episodes.Save(episode);
        var sut = _mocker.CreateInstance<PodcastGetService>();

        // Act
        var result = await sut.GetAsync(new PodcastGetRequest(podcast.Id), CancellationToken.None);

        // Assert
        result.Status.Should().Be(PodcastGetStatus.Found);
        result.HasBbcSoundsEpisode.Should().BeTrue();
    }

    [Fact(DisplayName =
        "When a podcast has only a services.bbcIplayer link, then GET maps hasBbcSoundsEpisode false, " +
        "because iPlayer is not Sounds evidence for brand-PID URL lookup (website #734).")]
    public async Task get_sets_has_bbc_sounds_episode_false_for_iplayer_only()
    {
        // Arrange
        var podcast = _fixture.CreatePodcast();
        await _podcasts.Save(podcast);
        var episode = _fixture.CreateStoredEpisode(podcast);
        EpisodeServicePresence.Upsert(
            episode,
            StreamingService.BbcIplayer,
            _fixture.Create<Uri>(),
            null);
        await _episodes.Save(episode);
        var sut = _mocker.CreateInstance<PodcastGetService>();

        // Act
        var result = await sut.GetAsync(new PodcastGetRequest(podcast.Id), CancellationToken.None);

        // Assert
        result.Status.Should().Be(PodcastGetStatus.Found);
        result.HasBbcSoundsEpisode.Should().BeFalse();
        podcast.ToDto(result.HasBbcSoundsEpisode).HasBbcSoundsEpisode.Should().BeFalse();
    }

    [Fact(DisplayName =
        "When no episode under the podcast has a BBC Sounds or legacy bbc link, then GET maps " +
        "hasBbcSoundsEpisode false so lookup is withheld and setting a brand PID requires confirm.")]
    public async Task get_sets_has_bbc_sounds_episode_false_without_evidence()
    {
        // Arrange
        var podcast = _fixture.CreatePodcast();
        await _podcasts.Save(podcast);
        await _episodes.Save(_fixture.CreateStoredEpisode(podcast));
        var sut = _mocker.CreateInstance<PodcastGetService>();

        // Act
        var result = await sut.GetAsync(new PodcastGetRequest(podcast.Id), CancellationToken.None);

        // Assert
        result.Status.Should().Be(PodcastGetStatus.Found);
        result.HasBbcSoundsEpisode.Should().BeFalse();
        podcast.ToDto(result.HasBbcSoundsEpisode).HasBbcSoundsEpisode.Should().BeFalse();
    }
}
