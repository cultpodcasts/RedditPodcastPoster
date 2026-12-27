using FluentAssertions;
using Moq;
using Moq.AutoMock;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.Models.Episodes;
using RedditPodcastPoster.Models.Podcasts;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using Xunit;

namespace HydrateEpisodePodcastProjections.Tests.BusinessRules;

public class HydrateEpisodePodcastProjectionsRules
{
    private readonly DomainTestFixture _fixture = new();
    private readonly AutoMocker _mocker = new();
    private readonly List<Podcast> _podcasts = [];
    private readonly Dictionary<Guid, List<Episode>> _episodesByPodcast = [];
    private readonly List<Episode> _saved = [];

    public HydrateEpisodePodcastProjectionsRules()
    {
        var podcasts = _mocker.GetMock<IPodcastRepository>();
        podcasts.Setup(r => r.GetAll())
            .Returns(() => _podcasts.ToAsyncEnumerable());
        podcasts.Setup(r => r.GetPodcast(It.IsAny<Guid>()))
            .ReturnsAsync((Guid id) => _podcasts.SingleOrDefault(p => p.Id == id));

        var episodes = _mocker.GetMock<IEpisodeRepository>();
        episodes.Setup(r => r.GetByPodcastId(It.IsAny<Guid>()))
            .Returns((Guid podcastId) =>
                (_episodesByPodcast.GetValueOrDefault(podcastId) ?? []).ToAsyncEnumerable());
        episodes.Setup(r => r.Save(It.IsAny<Episode>()))
            .Callback<Episode>(episode => _saved.Add(episode))
            .Returns(Task.CompletedTask);
    }

    [Fact(DisplayName =
        "A dry-run reports lagging episodes and writes nothing to Cosmos, because --apply is required for " +
        "episode saves (#1477).")]
    public async Task dry_run_reports_lag_and_does_not_save()
    {
        // Arrange
        var podcast = AddPodcast();
        var lagging = AddEpisode(podcast, hydrate: true);
        podcast.Name = _fixture.CreateTitle();
        AddEpisode(podcast, hydrate: true);
        var sut = _mocker.CreateInstance<HydrateEpisodePodcastProjectionsProcessor>();

        // Act
        var exitCode = await sut.Run(new HydrateEpisodePodcastProjectionsRequest { Apply = false });

        // Assert
        exitCode.Should().Be(0);
        _saved.Should().BeEmpty();
        lagging.PodcastName.Should().NotBe(podcast.Name.Trim());
    }

    [Fact(DisplayName =
        "Applying hydrates lagging episodes with SetPodcastProperties and saves them, leaving matching " +
        "episodes untouched, because only projection lag needs a Cosmos write (#1477).")]
    public async Task apply_saves_only_lagging_episodes_after_set_podcast_properties()
    {
        // Arrange
        var podcast = AddPodcast();
        podcast.SearchTerms = _fixture.CreateTitle();
        var lagging = AddEpisode(podcast, hydrate: true);
        var matching = AddEpisode(podcast, hydrate: true);
        podcast.Name = _fixture.CreateTitle();
        podcast.SearchTerms = _fixture.CreateTitle();
        matching.SetPodcastProperties(podcast);
        var sut = _mocker.CreateInstance<HydrateEpisodePodcastProjectionsProcessor>();

        // Act
        var exitCode = await sut.Run(new HydrateEpisodePodcastProjectionsRequest { Apply = true });

        // Assert
        exitCode.Should().Be(0);
        _saved.Should().ContainSingle().Which.Id.Should().Be(lagging.Id);
        lagging.PodcastName.Should().Be(podcast.Name.Trim());
        lagging.PublisherSearchTerms.Should().Be(podcast.SearchTerms.Trim());
        matching.PodcastName.Should().Be(podcast.Name.Trim());
        _saved.Should().NotContain(e => e.Id == matching.Id);
    }

    [Fact(DisplayName =
        "Applying clears a lagging parentRemoved when the live podcast is not removed, because a removed=false " +
        "podcast update does not always hydrate children and D1 eligibility reads the denorm (#1477).")]
    public async Task apply_clears_lagging_parent_removed()
    {
        // Arrange
        var podcast = AddPodcast();
        podcast.Removed = null;
        var lagging = AddEpisode(podcast, hydrate: true);
        lagging.ParentRemoved = true;
        var sut = _mocker.CreateInstance<HydrateEpisodePodcastProjectionsProcessor>();

        // Act
        var exitCode = await sut.Run(new HydrateEpisodePodcastProjectionsRequest { Apply = true });

        // Assert
        exitCode.Should().Be(0);
        _saved.Should().ContainSingle().Which.Id.Should().Be(lagging.Id);
        lagging.ParentRemoved.Should().BeNull();
    }

    [Fact(DisplayName =
        "A podcast-id filter scans only that podcast, because a targeted dry-run should not walk the whole " +
        "catalogue (#1477).")]
    public async Task podcast_id_filter_scans_only_that_podcast()
    {
        // Arrange
        var included = AddPodcast();
        var excluded = AddPodcast();
        var laggingIncluded = AddEpisode(included, hydrate: true);
        var laggingExcluded = AddEpisode(excluded, hydrate: true);
        included.Name = _fixture.CreateTitle();
        excluded.Name = _fixture.CreateTitle();
        var sut = _mocker.CreateInstance<HydrateEpisodePodcastProjectionsProcessor>();

        // Act
        var exitCode = await sut.Run(new HydrateEpisodePodcastProjectionsRequest
        {
            Apply = true,
            PodcastId = included.Id
        });

        // Assert
        exitCode.Should().Be(0);
        _saved.Should().ContainSingle().Which.Id.Should().Be(laggingIncluded.Id);
        laggingExcluded.PodcastName.Should().NotBe(excluded.Name.Trim());
    }

    private Podcast AddPodcast()
    {
        var podcast = _fixture.CreatePodcast();
        _podcasts.Add(podcast);
        _episodesByPodcast[podcast.Id] = [];
        return podcast;
    }

    private Episode AddEpisode(Podcast podcast, bool hydrate)
    {
        var episode = _fixture.CreateStoredEpisode(podcast);
        if (hydrate)
        {
            episode.SetPodcastProperties(podcast);
        }

        _episodesByPodcast[podcast.Id].Add(episode);
        return episode;
    }
}
