using FluentAssertions;
using Moq;
using Moq.AutoMock;
using RedditPodcastPoster.Episodes.TestSupport.Fakes;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.Models.Episodes;
using RedditPodcastPoster.Models.Podcasts;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using RedditPodcastPoster.PodcastServices.Abstractions.Heroes;
using RedditPodcastPoster.UrlSubmission.Categorisation;
using RedditPodcastPoster.UrlSubmission.Factories;
using RedditPodcastPoster.UrlSubmission.Models;
using RedditPodcastPoster.UrlSubmission.Planning;
using RedditPodcastPoster.UrlSubmission.Processors;
using Xunit;

namespace RedditPodcastPoster.UrlSubmission.Tests.BusinessRules.UrlSubmission;

/// <summary>
/// Podcast submits split into plan and commit (#1211 S4 / #1681): today's options write exactly as before, and
/// plan-only writes nothing and returns the plan.
/// </summary>
public class SubmitPlanPodcastRules
{
    private readonly DomainTestFixture _fixture = new();
    private readonly AutoMocker _mocker = new();
    private readonly InMemoryPodcastRepository _podcasts = new();
    private readonly InMemoryEpisodeRepository _episodes = new();

    public SubmitPlanPodcastRules()
    {
        _mocker.Use<IPodcastRepository>(_podcasts);
        _mocker.Use<IEpisodeRepository>(_episodes);
        _mocker.GetMock<IServiceLinkConflictGate>()
            .Setup(x => x.Evaluate(It.IsAny<CategorisedItem>(), It.IsAny<SubmitOptions>()))
            .Returns(new ServiceLinkConflictOutcome(ServiceLinkConflictOutcomeKind.Proceed));
    }

    [Fact(DisplayName =
        "With today's options (plan-only off), a new podcast submit saves the podcast before its episode, returns " +
        "no plan and promotes as before, because splitting submit into plan and commit must not change writes.")]
    public async Task immediate_new_podcast_saves_podcast_then_episode()
    {
        // Arrange
        var (podcast, episode) = NewPodcastFromFactory();
        var podcastsSavedWhenEpisodeSaved = -1;
        _episodes.OnSaving = () => podcastsSavedWhenEpisodeSaved = _podcasts.SavedPodcasts.Count;
        var sut = _mocker.CreateInstance<CategorisedItemProcessor>();

        // Act
        var result = await sut.ProcessCategorisedItem(NewItem(), Persisting());

        // Assert
        result.Plan.Should().BeNull();
        _podcasts.SavedPodcasts.Should().ContainSingle().Which.Id.Should().Be(podcast.Id);
        _episodes.SavedEpisodes.Should().ContainSingle().Which.Id.Should().Be(episode.Id);
        podcastsSavedWhenEpisodeSaved.Should().Be(1);
    }

    [Fact(DisplayName =
        "With plan-only on, a new podcast submit saves nothing and promotes no hero, and returns the podcast then " +
        "episode saves a commit would make.")]
    public async Task plan_only_new_podcast_writes_nothing()
    {
        // Arrange
        var (podcast, episode) = NewPodcastFromFactory();
        podcast.AlwaysPromoteAsHero = true;
        var sut = _mocker.CreateInstance<CategorisedItemProcessor>();

        // Act
        var result = await sut.ProcessCategorisedItem(NewItem(), Persisting() with { PlanOnly = true });

        // Assert
        _podcasts.SavedPodcasts.Should().BeEmpty();
        _episodes.SavedEpisodes.Should().BeEmpty();
        _mocker.GetMock<IHeroEpisodePromoter>().VerifyNoOtherCalls();
        result.EpisodeResult.Should().Be(SubmitResultState.Created);
        result.Plan!.Writes.Should().HaveCount(2);
        result.Plan.Writes[0].Should().BeOfType<SubmitPlanSavePodcast>().Which.Podcast.Should().BeSameAs(podcast);
        result.Plan.Writes[1].Should().BeOfType<SubmitPlanSaveEpisode>().Which.Episode.Should().BeSameAs(episode);
    }

    [Fact(DisplayName =
        "Committing a plan-only new-podcast submit's plan twice saves the same podcast and episode ids each time, " +
        "so a retried commit upserts rather than duplicating.")]
    public async Task committing_new_podcast_plan_twice_upserts_same_ids()
    {
        // Arrange
        var (podcast, episode) = NewPodcastFromFactory();
        var sut = _mocker.CreateInstance<CategorisedItemProcessor>();
        var planned = await sut.ProcessCategorisedItem(NewItem(), Persisting() with { PlanOnly = true });
        var committer = _mocker.CreateInstance<SubmitPlanCommitter>();

        // Act
        await committer.Commit(planned.Plan!);
        await committer.Commit(planned.Plan!);

        // Assert
        _podcasts.SavedPodcasts.Select(x => x.Id).Should().Equal(podcast.Id, podcast.Id);
        _episodes.SavedEpisodes.Select(x => x.Id).Should().Equal(episode.Id, episode.Id);
    }

    [Fact(DisplayName =
        "With plan-only on, an enriched episode on an existing podcast is not saved and is returned as the plan; " +
        "with plan-only off the same submit saves it and returns no plan.")]
    public async Task existing_podcast_episode_plan_only_versus_immediate()
    {
        // Arrange
        var podcast = _fixture.CreatePodcast();
        _podcasts.Seed(podcast);
        var episode = _fixture.CreateEpisode(e => e.PodcastId = podcast.Id);
        _mocker.GetMock<IPodcastProcessor>()
            .Setup(x => x.AddEpisodeToExistingPodcast(It.IsAny<CategorisedItem>()))
            .ReturnsAsync(new SubmitResult(SubmitResultState.Enriched, SubmitResultState.None, Episode: episode));
        var sut = _mocker.CreateInstance<CategorisedItemProcessor>();
        var item = new CategorisedItem(podcast, [episode], episode, null, null, null, null, Service.Spotify);

        // Act
        var planned = await sut.ProcessCategorisedItem(item, Persisting() with { PlanOnly = true });
        var savedAfterPlan = _episodes.SavedEpisodes.Count;
        var immediate = await sut.ProcessCategorisedItem(item, Persisting());

        // Assert
        savedAfterPlan.Should().Be(0);
        planned.Plan!.Writes.Should().ContainSingle().Which.Should().BeOfType<SubmitPlanSaveEpisode>()
            .Which.Episode.Id.Should().Be(episode.Id);
        immediate.Plan.Should().BeNull();
        _episodes.SavedEpisodes.Should().ContainSingle().Which.Id.Should().Be(episode.Id);
        _podcasts.SavedPodcasts.Should().BeEmpty();
        planned.EpisodeResult.Should().Be(immediate.EpisodeResult);
    }

    [Fact(DisplayName =
        "A dry run (persist off) still writes nothing and carries no plan, exactly as before plan-only existed.")]
    public async Task dry_run_is_unchanged()
    {
        // Arrange
        NewPodcastFromFactory();
        var sut = _mocker.CreateInstance<CategorisedItemProcessor>();

        // Act
        var result = await sut.ProcessCategorisedItem(
            NewItem(), new SubmitOptions(null, MatchOtherServices: true, PersistToDatabase: false));

        // Assert
        result.Plan.Should().BeNull();
        _podcasts.SavedPodcasts.Should().BeEmpty();
        _episodes.SavedEpisodes.Should().BeEmpty();
    }

    private (Podcast Podcast, Episode Episode) NewPodcastFromFactory()
    {
        var podcast = _fixture.CreatePodcast();
        var episode = _fixture.CreateEpisode(e => e.PodcastId = podcast.Id);
        _mocker.GetMock<IPodcastAndEpisodeFactory>()
            .Setup(x => x.CreatePodcastWithEpisode(It.IsAny<CategorisedItem>(), It.IsAny<string?>(), It.IsAny<string?>()))
            .ReturnsAsync(new CreatePodcastWithEpisodeResponse(podcast, episode, new SubmitEpisodeDetails(false, false, false)));
        return (podcast, episode);
    }

    private static CategorisedItem NewItem() => new(null, null, null, null, null, null, null, Service.Spotify);

    private static SubmitOptions Persisting() => new(null, MatchOtherServices: true, PersistToDatabase: true);
}
