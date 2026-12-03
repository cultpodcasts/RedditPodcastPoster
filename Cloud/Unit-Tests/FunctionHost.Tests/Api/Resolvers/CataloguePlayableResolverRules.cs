using RedditPodcastPoster.Models.Services;
using RedditPodcastPoster.Models.Podcasts;
using System.Linq.Expressions;
using FluentAssertions;
using Moq;
using Moq.AutoMock;
using Api.Models;
using Api.Resolvers;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.UrlShortening.Extensions;
using RedditPodcastPoster.Models.ContentKinds;
using RedditPodcastPoster.Models.Films;
using RedditPodcastPoster.Models.News;
using RedditPodcastPoster.Models.TvShows;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using Xunit;

namespace FunctionHost.Tests.Api.Resolvers;

public class CataloguePlayableResolverRules
{
    private readonly DomainTestFixture _fixture = new();
    private readonly AutoMocker _mocker = new();
    private NewsReport? _report;
    private NewsOrganisation? _organisation;
    private NewsShow? _newsShow;
    private TvShowEpisode? _tvEpisode;
    private TvShow? _show;
    private Film? _film;

    public CataloguePlayableResolverRules()
    {
        _mocker.GetMock<INewsReportRepository>()
            .Setup(r => r.GetBy(It.IsAny<Expression<Func<NewsReport, bool>>>()))
            .ReturnsAsync(() => _report);
        _mocker.GetMock<INewsOrganisationRepository>()
            .Setup(r => r.GetNewsOrganisation(It.IsAny<Guid>()))
            .ReturnsAsync(() => _organisation);
        _mocker.GetMock<INewsShowRepository>()
            .Setup(r => r.GetNewsShow(It.IsAny<Guid>()))
            .ReturnsAsync(() => _newsShow);
        _mocker.GetMock<ITvShowEpisodeRepository>()
            .Setup(r => r.GetBy(It.IsAny<Expression<Func<TvShowEpisode, bool>>>()))
            .ReturnsAsync(() => _tvEpisode);
        _mocker.GetMock<ITvShowRepository>()
            .Setup(r => r.GetTvShow(It.IsAny<Guid>()))
            .ReturnsAsync(() => _show);
        _mocker.GetMock<IFilmRepository>()
            .Setup(r => r.GetFilm(It.IsAny<Guid>()))
            .ReturnsAsync(() => _film);
    }

    private Task<CataloguePlayableResolution?> Resolve(Guid id) =>
        _mocker.CreateInstance<CataloguePlayableResolver>().Resolve(id, CancellationToken.None);

    private Task<CataloguePlayableResolution?> Resolve(Guid id, ContentKind expectedKind) =>
        _mocker.CreateInstance<CataloguePlayableResolver>().Resolve(id, expectedKind, CancellationToken.None);

    [Fact(DisplayName =
        "Plain English rule: when a news report has the id, then it resolves as NewsReport with its organisation as parent and slug, because the news route is /news/{organisation}/{shortId}.")]
    public async Task resolves_news_report_with_organisation_parent()
    {
        // Arrange
        _organisation = new NewsOrganisation(_fixture.CreateTitle()) { Id = _fixture.CreateGuid() };
        _report = new NewsReport(_fixture.CreateTitle()) { Id = _fixture.CreateGuid() };
        _report.SetNewsOrganisationProperties(_organisation);

        // Act
        var resolution = await Resolve(_report.Id);

        // Assert
        resolution.Should().NotBeNull();
        resolution!.ContentKind.Should().Be(ContentKind.NewsReport);
        resolution.ParentId.Should().Be(_organisation.Id);
        resolution.ParentName.Should().Be(_organisation.Name);
        resolution.Slug.Should().Be(_organisation.Name);
        resolution.Removed.Should().BeFalse();
        resolution.Projection.Episode.Id.Should().Be(_report.Id);
        resolution.Projection.Episode.Title.Should().Be(_report.Title);
        resolution.Projection.Podcast.Name.Should().Be(_organisation.Name);
    }

    [Fact(DisplayName =
        "Plain English rule: when a news report sits under a show, then it resolves under the show and its API path is nested under the outlet (/news/{outlet}/{show}/{shortId}), because #1616 makes the show the playable's parent and #1652 nests it under the organisation; a desk report keeps /news/{outlet}/{shortId}.")]
    public async Task resolves_show_report_with_show_parent_and_slug()
    {
        // Arrange
        _organisation = new NewsOrganisation(_fixture.CreateTitle()) { Id = _fixture.CreateGuid() };
        _newsShow = new NewsShow(_fixture.CreateTitle()) { Id = _fixture.CreateGuid() };
        _report = new NewsReport(_fixture.CreateTitle()) { Id = _fixture.CreateGuid() };
        _report.SetNewsOrganisationProperties(_organisation);
        _report.SetNewsShowProperties(_newsShow);

        // Act
        var resolution = await Resolve(_report.Id);

        // Assert
        resolution.Should().NotBeNull();
        resolution!.ContentKind.Should().Be(ContentKind.NewsReport);
        resolution.ParentId.Should().Be(_newsShow.Id);
        resolution.ParentName.Should().Be(_newsShow.Name);
        resolution.Slug.Should().Be(_newsShow.Name);
        resolution.Removed.Should().BeFalse();
        resolution.Projection.Podcast.Name.Should().Be(_newsShow.Name);
        resolution.Projection.NewsOrganisationName.Should().Be(_organisation.Name);
        PlayableKind.For(resolution).Path.Should().Be(
            CatalogueShortId.NewsShowReportPath(_organisation.Name, _newsShow.Name, _report.Id));
        PlayableKind.For(resolution).Slug.Should().Be(_newsShow.Name);
    }

    [Fact(DisplayName =
        "Plain English rule: when a desk news report has no show, then its API path is /news/{outlet}/{shortId}, because only reports under a show nest a second segment (#1652).")]
    public async Task desk_report_path_stays_under_the_outlet_only()
    {
        // Arrange
        _organisation = new NewsOrganisation(_fixture.CreateTitle()) { Id = _fixture.CreateGuid() };
        _report = new NewsReport(_fixture.CreateTitle()) { Id = _fixture.CreateGuid() };
        _report.SetNewsOrganisationProperties(_organisation);

        // Act
        var resolution = await Resolve(_report.Id);

        // Assert
        resolution!.Projection.NewsOrganisationName.Should().BeNull();
        PlayableKind.For(resolution).Path.Should().Be(
            CatalogueShortId.PlayablePath(_organisation.Name, _report.Id, ContentKind.NewsReport));
    }

    [Fact(DisplayName =
        "Plain English rule: when the organisation was renamed and the show report still carries the old denormalised outlet name, then the API path uses the live organisation name, because the organisation document is authoritative (#1652).")]
    public async Task show_report_path_uses_the_live_organisation_name()
    {
        // Arrange
        _organisation = new NewsOrganisation(_fixture.CreateTitle()) { Id = _fixture.CreateGuid() };
        _newsShow = new NewsShow(_fixture.CreateTitle()) { Id = _fixture.CreateGuid() };
        _report = new NewsReport(_fixture.CreateTitle()) { Id = _fixture.CreateGuid() };
        _report.SetNewsOrganisationProperties(_organisation);
        _report.SetNewsShowProperties(_newsShow);
        _organisation.Name = _fixture.CreateTitleNotContainedIn(_report.NewsOrganisationName!);

        // Act
        var resolution = await Resolve(_report.Id);

        // Assert
        PlayableKind.For(resolution!).Path.Should().Be(
            CatalogueShortId.NewsShowReportPath(_organisation.Name, _newsShow.Name, _report.Id));
    }

    [Fact(DisplayName =
        "Plain English rule: when a show report's show document is missing, then it still resolves under the show from the denormalised show pair, because the item must not vanish over a missing parent read.")]
    public async Task resolves_show_report_from_denormalised_show_when_parent_missing()
    {
        // Arrange
        _organisation = new NewsOrganisation(_fixture.CreateTitle()) { Id = _fixture.CreateGuid() };
        var showName = _fixture.CreateTitle();
        var show = new NewsShow(showName) { Id = _fixture.CreateGuid() };
        _report = new NewsReport(_fixture.CreateTitle()) { Id = _fixture.CreateGuid() };
        _report.SetNewsOrganisationProperties(_organisation);
        _report.SetNewsShowProperties(show);
        _newsShow = null;

        // Act
        var resolution = await Resolve(_report.Id);

        // Assert
        resolution!.ParentId.Should().Be(show.Id);
        resolution.Slug.Should().Be(showName);
        resolution.Removed.Should().BeFalse();
    }

    [Fact(DisplayName =
        "Plain English rule: when a TV episode's show document is missing, then it still resolves from the denormalised show id and name on the episode, because the item must not vanish from bookmarks over a missing parent read.")]
    public async Task resolves_tv_episode_from_denormalised_show_when_parent_missing()
    {
        // Arrange
        var show = new TvShow(_fixture.CreateTitle()) { Id = _fixture.CreateGuid() };
        _tvEpisode = new TvShowEpisode(_fixture.CreateTitle()) { Id = _fixture.CreateGuid() };
        _tvEpisode.SetTvShowProperties(show);

        // Act
        var resolution = await Resolve(_tvEpisode.Id);

        // Assert
        resolution!.ContentKind.Should().Be(ContentKind.TvShowEpisode);
        resolution.ParentId.Should().Be(show.Id);
        resolution.ParentName.Should().Be(show.Name);
        resolution.Removed.Should().BeFalse();
    }

    [Fact(DisplayName =
        "When the TV show is removed, then the TV episode resolves as removed with ParentRemoved, because a removed parent hides its episodes from public GET and blocks curator publish.")]
    public async Task resolves_tv_episode_as_removed_when_show_removed()
    {
        // Arrange
        _show = new TvShow(_fixture.CreateTitle()) { Id = _fixture.CreateGuid(), Removed = true };
        _tvEpisode = new TvShowEpisode(_fixture.CreateTitle()) { Id = _fixture.CreateGuid(), TvShowId = _show.Id };

        // Act
        var resolution = await Resolve(_tvEpisode.Id);

        // Assert
        resolution!.Removed.Should().BeTrue();
        resolution.ParentRemoved.Should().BeTrue();
    }

    [Fact(DisplayName =
        "Plain English rule: when a film has the id, then it resolves as Film with no parent and its own name as slug, because a film is a one-off with route /film/{name}/{shortId}.")]
    public async Task resolves_film_without_parent()
    {
        // Arrange
        _film = new Film(_fixture.CreateTitle()) { Id = _fixture.CreateGuid(), Removed = true };

        // Act
        var resolution = await Resolve(_film.Id);

        // Assert
        resolution!.ContentKind.Should().Be(ContentKind.Film);
        resolution.ParentId.Should().BeNull();
        resolution.ParentName.Should().BeNull();
        resolution.Slug.Should().Be(_film.Name);
        resolution.Removed.Should().BeTrue();
        resolution.ParentRemoved.Should().BeFalse();
        resolution.Projection.Episode.Title.Should().Be(_film.Name);
    }

    [Fact(DisplayName =
        "Plain English rule: when no news report, TV episode or film has the id, then nothing resolves, because the caller reports a normal not found.")]
    public async Task resolves_nothing_for_unknown_id()
    {
        // Arrange
        var id = _fixture.CreateGuid();

        // Act
        var resolution = await Resolve(id);

        // Assert
        resolution.Should().BeNull();
    }

    [Fact(DisplayName =
        "When Resolve is called with ContentKind.Film, then only the film repository is queried and a film id resolves as Film, because kind publish must not fan out to news and TV.")]
    public async Task kind_scoped_film_hits_only_film_repository()
    {
        // Arrange
        _film = new Film(_fixture.CreateTitle()) { Id = _fixture.CreateGuid() };
        var newsCalls = 0;
        var tvCalls = 0;
        _mocker.GetMock<INewsReportRepository>()
            .Setup(r => r.GetBy(It.IsAny<Expression<Func<NewsReport, bool>>>()))
            .Callback(() => newsCalls++)
            .ReturnsAsync(() => _report);
        _mocker.GetMock<ITvShowEpisodeRepository>()
            .Setup(r => r.GetBy(It.IsAny<Expression<Func<TvShowEpisode, bool>>>()))
            .Callback(() => tvCalls++)
            .ReturnsAsync(() => _tvEpisode);

        // Act
        var resolution = await Resolve(_film.Id, ContentKind.Film);

        // Assert
        resolution!.ContentKind.Should().Be(ContentKind.Film);
        resolution.Projection.Episode.Id.Should().Be(_film.Id);
        newsCalls.Should().Be(0);
        tvCalls.Should().Be(0);
    }

    [Fact(DisplayName =
        "When Resolve is called with ContentKind.NewsReport for a film id, then nothing resolves, because the kind-scoped path only reads the news report container.")]
    public async Task kind_scoped_news_misses_film_id()
    {
        // Arrange
        _film = new Film(_fixture.CreateTitle()) { Id = _fixture.CreateGuid() };

        // Act
        var resolution = await Resolve(_film.Id, ContentKind.NewsReport);

        // Assert
        resolution.Should().BeNull();
    }

    [Fact(DisplayName =
        "When a film's stored services hold a null entry, then it still resolves and the projection leaves that key out while keeping the real links, so the public and curator GETs for the film do not fail (#1508).")]
    public async Task resolves_film_with_null_services_entry()
    {
        // Arrange
        var youTubeUrl = _fixture.Create<Uri>();
        _film = new Film(_fixture.CreateTitle())
        {
            Id = _fixture.CreateGuid(),
            Services = new Dictionary<string, ServiceLink>
            {
                [ServiceKeys.Spotify] = null!,
                [ServiceKeys.YouTube] = new() { Url = youTubeUrl }
            }
        };

        // Act
        var resolution = await Resolve(_film.Id);

        // Assert
        var services = resolution!.Projection.Episode.Services;
        services.Should().NotContainKey(ServiceKeys.Spotify);
        services![ServiceKeys.YouTube].Url.Should().Be(youTubeUrl);
    }
}
