using FluentAssertions;
using Moq;
using Moq.AutoMock;
using RedditPodcastPoster.Catalogue.Authority;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.Models.Cosmos;
using RedditPodcastPoster.Models.Films;
using RedditPodcastPoster.Models.News;
using RedditPodcastPoster.Models.TvShows;
using RedditPodcastPoster.Persistence.Abstractions.FileKeys;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using RedditPodcastPoster.UrlSubmission.Planning;
using Xunit;

namespace RedditPodcastPoster.UrlSubmission.Tests.BusinessRules.UrlSubmission;

/// <summary>Committing a submit plan (#1211 / #1681): order, idempotency, and file keys only at commit.</summary>
public class SubmitPlanCommitterRules
{
    private readonly DomainTestFixture _fixture = new();
    private readonly AutoMocker _mocker = new();
    private readonly List<string> _writes = [];

    public SubmitPlanCommitterRules()
    {
        _mocker.GetMock<IFileKeyAllocator>()
            .Setup(x => x.Allocate(It.IsAny<FileKeyKind>(), It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<string?>()))
            .ReturnsAsync((FileKeyKind kind, string name, Guid id, string? _) =>
            {
                _writes.Add($"allocate {kind} {name} {id}");
                return $"{kind}-{id:N}";
            });
        _mocker.GetMock<IFilmRepository>()
            .Setup(x => x.Save(It.IsAny<Film>()))
            .Callback<Film>(film => _writes.Add($"save film {film.Id}"))
            .Returns(Task.CompletedTask);
        _mocker.GetMock<ITvShowRepository>()
            .Setup(x => x.Save(It.IsAny<TvShow>()))
            .Callback<TvShow>(show => _writes.Add($"save show {show.Id}"))
            .Returns(Task.CompletedTask);
        _mocker.GetMock<ITvShowRepository>()
            .Setup(x => x.Update(It.IsAny<Guid>(), It.IsAny<Func<TvShow, bool>>()))
            .ReturnsAsync((Guid id, Func<TvShow, bool> mutate) =>
            {
                _writes.Add($"update show {id}");
                var latest = new TvShow(_fixture.CreateTitle()) { Id = id };
                mutate(latest);
                return latest;
            });
        _mocker.GetMock<ITvShowEpisodeRepository>()
            .Setup(x => x.Save(It.IsAny<TvShowEpisode>()))
            .Callback<TvShowEpisode>(episode => _writes.Add($"save tv episode {episode.Id}"))
            .Returns(Task.CompletedTask);
        _mocker.GetMock<INewsOrganisationRepository>()
            .Setup(x => x.Save(It.IsAny<NewsOrganisation>()))
            .Callback<NewsOrganisation>(organisation => _writes.Add($"save organisation {organisation.Id}"))
            .Returns(Task.CompletedTask);
        _mocker.GetMock<INewsReportRepository>()
            .Setup(x => x.Save(It.IsAny<NewsReport>()))
            .Callback<NewsReport>(report => _writes.Add($"save report {report.Id}"))
            .Returns(Task.CompletedTask);
        _mocker.GetMock<IPodcastRepository>()
            .Setup(x => x.Save(It.IsAny<Podcast>()))
            .Callback<Podcast>(podcast => _writes.Add($"save podcast {podcast.Id}"))
            .Returns(Task.CompletedTask);
        _mocker.GetMock<IEpisodeRepository>()
            .Setup(x => x.Save(It.IsAny<Episode>()))
            .Callback<Episode>(episode => _writes.Add($"save episode {episode.Id}"))
            .Returns(Task.CompletedTask);
    }

    [Fact(DisplayName =
        "Committing a plan applies its writes in plan order, allocating a new parent's file key from the planned " +
        "name immediately before the parent is saved, replacing the constructor's provisional key, " +
        "because the parent must exist before its child points at it.")]
    public async Task commit_applies_writes_in_order()
    {
        // Arrange
        var plannedName = _fixture.CreateTitle();
        var organisation = new NewsOrganisation(plannedName);
        var report = new NewsReport(_fixture.CreateTitle());
        var plan = SubmitPlan.Of(
            new SubmitPlanCreatePublisher(organisation, FileKeyKind.NewsOrganisation, plannedName),
            new SubmitPlanSavePlayable(report));
        organisation.Name = _fixture.CreateTitle();

        // Act
        await FullCommitter().Commit(plan);

        // Assert
        _writes.Should().Equal(
            $"allocate {FileKeyKind.NewsOrganisation} {plannedName} {organisation.Id}",
            $"save organisation {organisation.Id}",
            $"save report {report.Id}");
        organisation.FileKey.Should().Be($"{FileKeyKind.NewsOrganisation}-{organisation.Id:N}");
    }

    [Fact(DisplayName =
        "Committing the same plan twice upserts the same documents by id and asks for the file key with the same " +
        "name and id both times, which the allocator answers with the key that id already claimed, " +
        "so a retried commit never creates a duplicate or re-keys the parent.")]
    public async Task commit_twice_does_not_duplicate()
    {
        // Arrange
        var film = new Film(_fixture.CreateTitle());
        var plan = SubmitPlan.Of(new SubmitPlanCreatePublisher(film, FileKeyKind.Film, film.Name));
        var committer = FullCommitter();

        // Act
        await committer.Commit(plan);
        await committer.Commit(plan);

        // Assert
        _writes.Should().Equal(
            $"allocate {FileKeyKind.Film} {film.Name} {film.Id}",
            $"save film {film.Id}",
            $"allocate {FileKeyKind.Film} {film.Name} {film.Id}",
            $"save film {film.Id}");
        film.FileKey.Should().Be($"{FileKeyKind.Film}-{film.Id:N}");
    }

    [Fact(DisplayName =
        "A plan that fills identity ids on an existing TV show updates a fresh copy of that show by id, " +
        "because a full-document upsert could drop a trailer attached since the submit read the show (RPP #1412).")]
    public async Task existing_show_identity_is_an_etag_guarded_update()
    {
        // Arrange
        var showId = _fixture.CreateGuid();
        var ids = new CatalogueAuthorityIds(null, _fixture.CreateTmdbId(), null);
        var episode = new TvShowEpisode(_fixture.CreateTitle());
        var plan = SubmitPlan.Of(new SubmitPlanApplyTvShowIdentity(showId, ids), new SubmitPlanSavePlayable(episode));

        // Act
        await FullCommitter().Commit(plan);

        // Assert
        _writes.Should().Equal($"update show {showId}", $"save tv episode {episode.Id}");
        _mocker.GetMock<ICatalogueIdentityEnricher>()
            .Verify(x => x.ApplyMissing(It.Is<TvShow>(show => show.Id == showId), ids), Times.Once);
        _mocker.GetMock<ITvShowRepository>().Verify(x => x.Save(It.IsAny<TvShow>()), Times.Never);
    }

    [Fact(DisplayName =
        "A committer missing a store a write needs throws before writing anything, " +
        "so a partly applied plan cannot come from a wiring mistake.")]
    public async Task missing_store_writes_nothing()
    {
        // Arrange
        var podcast = _fixture.CreatePodcast();
        var report = new NewsReport(_fixture.CreateTitle());
        var plan = SubmitPlan.Of(new SubmitPlanSavePodcast(podcast), new SubmitPlanSavePlayable(report));
        var committer = new SubmitPlanCommitter(podcasts: _mocker.GetMock<IPodcastRepository>().Object);

        // Act
        var act = () => committer.Commit(plan);

        // Assert
        await act.Should().ThrowAsync<InvalidOperationException>();
        _writes.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "A podcast plan saves the podcast then its episode, the order today's new-podcast submit uses.")]
    public async Task podcast_plan_saves_podcast_then_episode()
    {
        // Arrange
        var podcast = _fixture.CreatePodcast();
        var episode = _fixture.CreateEpisode(e => e.PodcastId = podcast.Id);
        var plan = SubmitPlan.Of(new SubmitPlanSavePodcast(podcast), new SubmitPlanSaveEpisode(episode));

        // Act
        await FullCommitter().Commit(plan);

        // Assert
        _writes.Should().Equal($"save podcast {podcast.Id}", $"save episode {episode.Id}");
    }

    private SubmitPlanCommitter FullCommitter() => _mocker.CreateInstance<SubmitPlanCommitter>();
}
