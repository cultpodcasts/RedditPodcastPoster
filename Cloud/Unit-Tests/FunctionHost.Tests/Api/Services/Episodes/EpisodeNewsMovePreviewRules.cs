using System.Linq.Expressions;
using Api.Dtos;
using Api.Handlers;
using Api.Handlers.Episodes;
using Api.Models;
using Api.Services.Catalogue;
using Api.Services.Episodes;
using FluentAssertions;
using Microsoft.Azure.Functions.Worker.Http;
using Microsoft.Extensions.Time.Testing;
using Moq;
using Moq.AutoMock;
using RedditPodcastPoster.CloudflareRedirect.Models;
using RedditPodcastPoster.Episodes.TestSupport.Fakes;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.Models.Episodes;
using RedditPodcastPoster.Models.Films;
using RedditPodcastPoster.Models.News;
using RedditPodcastPoster.Models.Podcasts;
using RedditPodcastPoster.Models.TvShows;
using RedditPodcastPoster.Persistence.Abstractions.FileKeys;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using Xunit;
using EpisodeNewsMoveRequest = Api.Models.EpisodeNewsMoveRequest;

namespace FunctionHost.Tests.Api.Services.Episodes;

/// <summary>cultpodcasts/Api#501: the look-only trial run of "Move to news".</summary>
public class EpisodeNewsMovePreviewRules
{
    private readonly DomainTestFixture _fixture = new();
    private readonly AutoMocker _mocker = new();
    private readonly InMemoryPodcastRepository _podcasts = new();
    private readonly InMemoryEpisodeRepository _episodes = new();
    private readonly List<NewsOrganisation> _organisations = [];
    private readonly List<Film> _films = [];
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 6, 1, 0, 0, 0, TimeSpan.Zero));
    private readonly Podcast _podcast;
    private readonly Episode _episode;

    public EpisodeNewsMovePreviewRules()
    {
        _mocker.Use<IPodcastRepository>(_podcasts);
        _mocker.Use<IEpisodeRepository>(_episodes);
        _mocker.Use<TimeProvider>(_time);
        _mocker.GetMock<INewsOrganisationRepository>()
            .Setup(r => r.GetAllBy(It.IsAny<Expression<Func<NewsOrganisation, bool>>>()))
            .Returns((Expression<Func<NewsOrganisation, bool>> selector) =>
                _organisations.Where(selector.Compile()).ToAsyncEnumerable());
        _mocker.GetMock<INewsReportRepository>()
            .Setup(r => r.GetAllBy(It.IsAny<Expression<Func<NewsReport, bool>>>()))
            .Returns(Array.Empty<NewsReport>().ToAsyncEnumerable());
        _mocker.GetMock<ITvShowEpisodeRepository>()
            .Setup(r => r.GetAllBy(It.IsAny<Expression<Func<TvShowEpisode, bool>>>()))
            .Returns(Array.Empty<TvShowEpisode>().ToAsyncEnumerable());
        _mocker.GetMock<IFilmRepository>()
            .Setup(r => r.GetAllBy(It.IsAny<Expression<Func<Film, bool>>>()))
            .Returns((Expression<Func<Film, bool>> selector) => _films.Where(selector.Compile()).ToAsyncEnumerable());
        _mocker.GetMock<ICatalogueNameRedirectGuard>()
            .Setup(g => g.Check(CatalogueRedirectKind.NewsOrganisation, It.IsAny<string>()))
            .ReturnsAsync(new CatalogueNameRedirectCheck(CatalogueNameRedirectOutcome.Clear));

        _podcast = _fixture.CreatePodcast();
        _podcasts.Save(_podcast).GetAwaiter().GetResult();
        _episode = new Episode
        {
            Id = _fixture.CreateGuid(),
            PodcastId = _podcast.Id,
            Title = _fixture.CreateTitle(),
            ReleaseUtc = _time.GetUtcNow().UtcDateTime.AddDays(-30)
        };
        _episodes.Save(_episode).GetAwaiter().GetResult();
    }

    private EpisodeNewsMovePreviewService Sut() => _mocker.CreateInstance<EpisodeNewsMovePreviewService>();

    private NewsOrganisation Organisation()
    {
        var organisation = new NewsOrganisation(_fixture.CreateTitle()) { Id = _fixture.CreateGuid() };
        _organisations.Add(organisation);
        return organisation;
    }

    private EpisodeNewsMoveCommand Command(string name, bool create = true, Guid? episodeId = null) =>
        new(_podcast.Id, episodeId ?? _episode.Id,
            new EpisodeNewsMoveRequest { NewsOrganisationName = name, CreateOrganisation = create });

    [Fact(DisplayName = "A trial move to a new organisation says it would be created and writes nothing.")]
    public async Task new_organisation_is_not_created()
    {
        // Arrange
        var name = _fixture.CreateTitle();

        // Act
        var preview = await Sut().PreviewAsync(Command(name), CancellationToken.None);

        // Assert
        preview.WouldCreateOrganisation.Should().BeTrue();
        preview.NewsOrganisationId.Should().BeNull();
        preview.Plan!.ToMove.Select(x => x.Id).Should().Equal(_episode.Id);
        preview.Warnings.Should().BeEmpty();
        _mocker.GetMock<INewsOrganisationRepository>().Verify(
            r => r.Save(It.IsAny<NewsOrganisation>()), Times.Never);
        _mocker.GetMock<INewsReportRepository>().Verify(r => r.Save(It.IsAny<NewsReport>()), Times.Never);
        _mocker.GetMock<IFileKeyAllocator>().VerifyNoOtherCalls();
        (await _episodes.GetEpisode(_podcast.Id, _episode.Id)).Should().NotBeNull();
    }

    [Fact(DisplayName = "Creating an organisation that already exists is warned about: the episode would join it.")]
    public async Task existing_organisation_is_reported()
    {
        // Arrange
        var organisation = Organisation();

        // Act
        var preview = await Sut().PreviewAsync(Command(organisation.Name), CancellationToken.None);

        // Assert
        preview.WouldCreateOrganisation.Should().BeFalse();
        preview.NewsOrganisationId.Should().Be(organisation.Id);
        preview.Warnings.Should().ContainSingle().Which.Should().Contain("already exists");
    }

    [Fact(DisplayName = "A recently released or removed episode is warned about.")]
    public async Task recent_and_removed_are_warned()
    {
        // Arrange
        _episode.ReleaseUtc = _time.GetUtcNow().UtcDateTime.AddDays(-1);
        _episode.Removed = true;
        await _episodes.Save(_episode);

        // Act
        var preview = await Sut().PreviewAsync(Command(Organisation().Name), CancellationToken.None);

        // Assert
        preview.Warnings.Should().Contain(x => x.Contains("#1068"));
        preview.Warnings.Should().Contain(x => x.Contains("removed"));
    }

    [Fact(DisplayName = "A trial run refuses what the move refuses: no organisation, a missing episode, a film.")]
    public async Task refusals_match_the_write()
    {
        // Arrange
        var organisation = Organisation();
        var film = new Film(_fixture.CreateTitle()) { Id = _fixture.CreateGuid() };
        _films.Add(film);
        var sut = Sut();

        // Act
        var unknown = await sut.PreviewAsync(Command(_fixture.CreateTitle(), create: false), CancellationToken.None);
        var missing = await sut.PreviewAsync(
            Command(organisation.Name, episodeId: _fixture.CreateGuid()), CancellationToken.None);
        var conflict = await sut.PreviewAsync(
            Command(organisation.Name, episodeId: film.Id), CancellationToken.None);

        // Assert
        unknown.Refusal!.Status.Should().Be(EpisodeNewsMoveStatus.NotFound);
        missing.Plan!.NotFound.Should().HaveCount(1);
        conflict.Plan!.Conflicts.Should().Equal(film.Id);
    }

    [Fact(DisplayName = "A trial run answers 200 with the plan and the episode's current values.")]
    public async Task handler_returns_the_plan()
    {
        // Arrange
        var name = _fixture.CreateTitle();
        _mocker.Use<IEpisodeNewsMovePreviewService>(Sut());
        var ctx = _mocker.GetMock<IHandlerContext>();
        ctx.Setup(c => c.Ok(It.IsAny<EpisodeNewsMovePreviewResponse>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((HttpResponseData)null!);

        // Act
        await _mocker.CreateInstance<PostEpisodeNewsMovePreviewHandler>()
            .Handle(ctx.Object, Command(name), CancellationToken.None);

        // Assert
        ctx.Verify(c => c.Ok(
            It.Is<EpisodeNewsMovePreviewResponse>(r =>
                r.WouldBeAccepted && r.WouldCreateOrganisation && r.NewsOrganisationName == name &&
                r.Episode!.Title == _episode.Title && r.Error == null),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact(DisplayName = "An invalid trial-run body is a bad request.")]
    public async Task invalid_body_is_refused()
    {
        // Arrange
        var command = new EpisodeNewsMoveCommand(_podcast.Id, _episode.Id, new EpisodeNewsMoveRequest());

        // Act
        var preview = await Sut().PreviewAsync(command, CancellationToken.None);

        // Assert
        preview.Status.Should().Be(EpisodeNewsMovePreviewStatus.BadRequest);
    }
}
