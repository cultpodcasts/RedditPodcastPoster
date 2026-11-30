using Api.Models;
using Api.Services.Podcasts;
using Azure.Search.Documents;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Moq.AutoMock;
using RedditPodcastPoster.Episodes.TestSupport.Fakes;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.Models.Episodes;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using Xunit;
using Podcast = RedditPodcastPoster.Models.Podcasts.Podcast;

namespace FunctionHost.Tests.BusinessRules.Podcasts;

public class PodcastUpdateServiceEpisodeProjectionHydrationRules
{
    private readonly DomainTestFixture _fixture = new();
    private readonly AutoMocker _mocker = new();
    private readonly InMemoryPodcastRepository _podcasts = new();
    private readonly InMemoryEpisodeRepository _episodes = new();

    public PodcastUpdateServiceEpisodeProjectionHydrationRules()
    {
        _mocker.Use<IPodcastRepository>(_podcasts);
        _mocker.Use<IEpisodeRepository>(_episodes);
        _mocker.Use(CreateUninitializedSearchClient());
        _mocker.Use(new PodcastChangeApplier(
            _mocker.GetMock<ILogger<PodcastChangeApplier>>().Object));
        _mocker.Use(new PodcastEpisodeProjectionHelper(_episodes));
        _mocker.GetMock<ILogger<PodcastUpdateService>>();
    }

    [Fact(DisplayName =
        "A podcast search-terms-only edit hydrates each episode's publisherSearchTerms via SetPodcastProperties, " +
        "because episodes denormalise publisher search terms and a terms-only change must not leave them lagging (#1621).")]
    public async Task search_terms_only_edit_hydrates_publisher_search_terms()
    {
        // Arrange
        var previousTerms = _fixture.CreateTitle();
        var nextTerms = _fixture.CreateTitleNotContainedIn(previousTerms);
        var podcast = SeedPodcast(p => p.SearchTerms = previousTerms);
        var episode = SeedEpisode(podcast, e =>
        {
            e.PublisherSearchTerms = previousTerms;
            e.ParentRemoved = null;
        });

        // Act
        var result = await Update(podcast.Id, new PodcastChangeRequest { SearchTerms = nextTerms });

        // Assert
        result.Status.Should().Be(PodcastUpdateStatus.Accepted);
        _podcasts.GetStored(podcast.Id).SearchTerms.Should().Be(nextTerms);
        _episodes.GetStored(episode.Id).PublisherSearchTerms.Should().Be(nextTerms);
        _episodes.SavedEpisodes.Should().ContainSingle(e => e.Id == episode.Id);
    }

    [Fact(DisplayName =
        "Clearing podcast.removed hydrates episodes so parentRemoved becomes false/null, because hydrate must run " +
        "on restore as well as on soft-delete — otherwise parentRemoved: true lingers (#1621).")]
    public async Task clearing_removed_hydrates_parent_removed()
    {
        // Arrange
        var podcast = SeedPodcast(p => p.Removed = true);
        var episode = SeedEpisode(podcast, e => e.ParentRemoved = true);

        // Act
        var result = await Update(podcast.Id, new PodcastChangeRequest { Removed = false });

        // Assert
        result.Status.Should().Be(PodcastUpdateStatus.Accepted);
        _podcasts.GetStored(podcast.Id).Removed.Should().Be(false);
        _episodes.GetStored(episode.Id).ParentRemoved.Should().Be(false);
        _episodes.SavedEpisodes.Should().ContainSingle(e => e.Id == episode.Id);
    }

    [Fact(DisplayName =
        "Setting podcast.removed still hydrates episodes with parentRemoved true, because soft-delete must stamp " +
        "the denormalised projection the same way a restore clears it (#1621).")]
    public async Task setting_removed_hydrates_parent_removed()
    {
        // Arrange
        var podcast = SeedPodcast(p => p.Removed = null);
        var episode = SeedEpisode(podcast, e => e.ParentRemoved = null);

        // Act
        var result = await Update(podcast.Id, new PodcastChangeRequest { Removed = true });

        // Assert
        result.Status.Should().Be(PodcastUpdateStatus.Accepted);
        _episodes.GetStored(episode.Id).ParentRemoved.Should().Be(true);
        _episodes.SavedEpisodes.Should().ContainSingle(e => e.Id == episode.Id);
    }

    [Fact(DisplayName =
        "HydrateDetachedEpisodePodcastProjection trims podcast name and search terms onto the episode, because " +
        "it uses SetPodcastProperties for consistency with the one-off hydrate tool (#1621).")]
    public async Task helper_trims_name_and_search_terms_via_set_podcast_properties()
    {
        // Arrange
        var nameCore = _fixture.CreateTitle();
        var termsCore = _fixture.CreateTitle();
        var podcast = _fixture.CreatePodcast(p =>
        {
            p.Name = $"  {nameCore}  ";
            p.SearchTerms = $"  {termsCore}  ";
            p.Removed = null;
        });
        var episode = _fixture.CreateStoredEpisode(podcast, e =>
        {
            e.PodcastName = _fixture.CreateTitleNotContainedIn(nameCore);
            e.PublisherSearchTerms = _fixture.CreateTitleNotContainedIn(termsCore);
            e.ParentRemoved = true;
        });
        _episodes.Seed(episode);
        var helper = new PodcastEpisodeProjectionHelper(_episodes);

        // Act
        await helper.HydrateDetachedEpisodePodcastProjection(podcast, CancellationToken.None);

        // Assert
        var stored = _episodes.GetStored(episode.Id);
        stored.PodcastName.Should().Be(nameCore);
        stored.PublisherSearchTerms.Should().Be(termsCore);
        stored.ParentRemoved.Should().BeNull();
    }

    [Fact(DisplayName =
        "An unrelated podcast edit that does not change name, search terms, or removed does not hydrate episodes, " +
        "because projection work is reserved for fields episodes denormalise (#1621).")]
    public async Task unrelated_edit_does_not_hydrate()
    {
        // Arrange
        var laggingTerms = _fixture.CreateTitle();
        var podcast = SeedPodcast(p =>
        {
            p.SearchTerms = _fixture.CreateTitleNotContainedIn(laggingTerms);
            p.TwitterHandle = _fixture.Create<string>();
        });
        var episode = SeedEpisode(podcast, e =>
        {
            e.PublisherSearchTerms = laggingTerms;
            e.ParentRemoved = true;
        });
        var nextHandle = _fixture.CreateTitleNotContainedIn(podcast.TwitterHandle ?? string.Empty);

        // Act
        var result = await Update(podcast.Id, new PodcastChangeRequest { TwitterHandle = nextHandle });

        // Assert
        result.Status.Should().Be(PodcastUpdateStatus.Accepted);
        _episodes.GetStored(episode.Id).PublisherSearchTerms.Should().Be(laggingTerms);
        _episodes.GetStored(episode.Id).ParentRemoved.Should().Be(true);
        _episodes.SavedEpisodes.Should().BeEmpty();
    }

    private Podcast SeedPodcast(Action<Podcast>? configure = null)
    {
        var podcast = _fixture.CreatePodcast(configure);
        _podcasts.Seed(podcast);
        return podcast;
    }

    private Episode SeedEpisode(Podcast podcast, Action<Episode> configure)
    {
        var episode = _fixture.CreateStoredEpisode(podcast, configure);
        _episodes.Seed(episode);
        return episode;
    }

    private Task<PodcastUpdateResult> Update(Guid podcastId, PodcastChangeRequest change) =>
        _mocker.CreateInstance<PodcastUpdateService>().UpdateAsync(
            new PodcastChangeRequestWrapper(podcastId, change),
            CancellationToken.None);

#pragma warning disable SYSLIB0050
    private static SearchClient CreateUninitializedSearchClient() =>
        (SearchClient)System.Runtime.Serialization.FormatterServices.GetUninitializedObject(typeof(SearchClient));
#pragma warning restore SYSLIB0050
}
