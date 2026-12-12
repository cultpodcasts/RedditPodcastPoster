using System.Linq.Expressions;
using System.Text.Json;
using System.Text.Json.Serialization;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Moq.AutoMock;
using RedditPodcastPoster.EntitySearchIndexer.D1Search;
using RedditPodcastPoster.Episodes.TestSupport.Fakes;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.Models.Films;
using RedditPodcastPoster.Models.News;
using RedditPodcastPoster.Models.TvShows;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using Xunit;

namespace Indexer.Tests.BusinessRules;

/// <summary>
/// #1414: the belongs-to-news-org facet of a D1 search document. A TV episode carries its show's owning news
/// organisation; every other document carries none.
/// </summary>
public class D1SearchNewsOrganisationFacetRules
{
    private static readonly JsonSerializerOptions WireJson = new()
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    private readonly DomainTestFixture _fixture = new();
    private readonly AutoMocker _mocker = new();
    private readonly List<TvShowEpisode> _tvEpisodes = [];

    public D1SearchNewsOrganisationFacetRules()
    {
        _mocker.Use<IEpisodeRepository>(new InMemoryEpisodeRepository());
        _mocker.Use<IPodcastRepository>(new InMemoryPodcastRepository());
        _mocker.Use<ILogger<D1SearchCatalogue>>(NullLogger<D1SearchCatalogue>.Instance);
        _mocker.GetMock<ITvShowEpisodeRepository>()
            .Setup(r => r.GetAllBy(It.IsAny<Expression<Func<TvShowEpisode, bool>>>()))
            .Returns((Expression<Func<TvShowEpisode, bool>> p) => _tvEpisodes.Where(p.Compile()).ToAsyncEnumerable());
        _mocker.GetMock<INewsReportRepository>()
            .Setup(r => r.GetAllBy(It.IsAny<Expression<Func<NewsReport, bool>>>()))
            .Returns(Array.Empty<NewsReport>().ToAsyncEnumerable());
        _mocker.GetMock<IFilmRepository>()
            .Setup(r => r.GetAllBy(It.IsAny<Expression<Func<Film, bool>>>()))
            .Returns(Array.Empty<Film>().ToAsyncEnumerable());
    }

    private TvShowEpisode TvEpisode(Guid showId) =>
        new(_fixture.CreateTitle()) { Id = _fixture.CreateGuid(), TvShowId = showId, Timestamp = 100 };

    private void ShowOwnedBy(Guid showId, Guid? organisationId) =>
        _mocker.GetMock<ITvShowRepository>()
            .Setup(r => r.GetTvShow(showId))
            .ReturnsAsync(new TvShow(_fixture.CreateTitle()) { Id = showId, NewsOrganisationId = organisationId });

    [Fact(DisplayName =
        "A TV episode's D1 document carries the id of the news organisation that owns its show, as a string.")]
    public void tv_episode_document_carries_the_owning_organisation()
    {
        // Arrange
        var organisationId = _fixture.CreateGuid();
        var episode = TvEpisode(_fixture.CreateGuid());

        // Act
        var document = D1SearchDocuments.For(episode, organisationId);

        // Assert
        document.NewsOrganisationId.Should().Be(organisationId.ToString());
    }

    [Fact(DisplayName =
        "A TV episode of a show with no owning organisation has no newsOrganisationId, and the field is left out of " +
        "the JSON, so documents are byte-for-byte unchanged until a show has an organisation.")]
    public void unowned_tv_episode_omits_the_field_from_the_json()
    {
        // Arrange
        var episode = TvEpisode(_fixture.CreateGuid());

        // Act
        var unowned = D1SearchDocuments.For(episode);
        var emptyId = D1SearchDocuments.For(episode, Guid.Empty);
        var json = JsonSerializer.Serialize(unowned, WireJson);

        // Assert
        unowned.NewsOrganisationId.Should().BeNull();
        emptyId.NewsOrganisationId.Should().BeNull();
        json.Should().NotContain("newsOrganisationId");
    }

    [Fact(DisplayName =
        "A news report and a film never carry newsOrganisationId, because the facet is only for TV episodes " +
        "(a report already has its organisation as its own parent).")]
    public void news_report_and_film_never_carry_the_facet()
    {
        // Arrange
        var report = new NewsReport(_fixture.CreateTitle())
        {
            Id = _fixture.CreateGuid(),
            NewsOrganisationId = _fixture.CreateGuid(),
            NewsOrganisationName = _fixture.CreateTitle()
        };
        var film = new Film(_fixture.CreateTitle()) { Id = _fixture.CreateGuid() };

        // Act
        var reportDocument = D1SearchDocuments.For(report);
        var filmDocument = D1SearchDocuments.For(film);

        // Assert
        reportDocument.NewsOrganisationId.Should().BeNull();
        filmDocument.NewsOrganisationId.Should().BeNull();
    }

    [Fact(DisplayName =
        "The D1 catalogue gives each TV episode the owning organisation of its show and reads each show once per read, " +
        "not once per episode, so the facet costs one point read per show.")]
    public async Task catalogue_resolves_the_show_once_per_read()
    {
        // Arrange
        var organisationId = _fixture.CreateGuid();
        var ownedShow = _fixture.CreateGuid();
        var unownedShow = _fixture.CreateGuid();
        ShowOwnedBy(ownedShow, organisationId);
        ShowOwnedBy(unownedShow, null);
        var owned = new[] { TvEpisode(ownedShow), TvEpisode(ownedShow), TvEpisode(ownedShow) };
        var unowned = TvEpisode(unownedShow);
        _tvEpisodes.AddRange(owned);
        _tvEpisodes.Add(unowned);
        var sut = _mocker.CreateInstance<D1SearchCatalogue>();

        // Act
        var candidates = await sut.Read(0, CancellationToken.None).ToListAsync();

        // Assert
        candidates.Where(c => owned.Any(e => e.Id.ToString() == c.Id))
            .Should().OnlyContain(c => c.Document!.NewsOrganisationId == organisationId.ToString());
        candidates.Single(c => c.Id == unowned.Id.ToString()).Document!.NewsOrganisationId.Should().BeNull();
        _mocker.GetMock<ITvShowRepository>().Verify(r => r.GetTvShow(ownedShow), Times.Once);
        _mocker.GetMock<ITvShowRepository>().Verify(r => r.GetTvShow(unownedShow), Times.Once);
    }

    [Fact(DisplayName =
        "Reading TV episodes by id (the push retry and reconcile path) also carries the owning organisation of the " +
        "show, so a retried document is never sent without the facet.")]
    public async Task read_by_ids_carries_the_facet()
    {
        // Arrange
        var organisationId = _fixture.CreateGuid();
        var showId = _fixture.CreateGuid();
        ShowOwnedBy(showId, organisationId);
        var episode = TvEpisode(showId);
        _tvEpisodes.Add(episode);
        var sut = _mocker.CreateInstance<D1SearchCatalogue>();

        // Act
        var candidates = await sut.ReadByIds([episode.Id.ToString()], CancellationToken.None).ToListAsync();

        // Assert
        candidates.Single().Document!.NewsOrganisationId.Should().Be(organisationId.ToString());
    }

    [Fact(DisplayName =
        "A removed TV episode is excluded without reading its show, and a TV episode whose show is missing is still " +
        "indexed with no facet.")]
    public async Task excluded_episode_skips_the_show_read_and_a_missing_show_has_no_facet()
    {
        // Arrange
        var removed = TvEpisode(_fixture.CreateGuid());
        removed.Removed = true;
        var orphan = TvEpisode(_fixture.CreateGuid());
        _tvEpisodes.AddRange([removed, orphan]);
        var sut = _mocker.CreateInstance<D1SearchCatalogue>();

        // Act
        var candidates = await sut.Read(0, CancellationToken.None).ToListAsync();

        // Assert
        candidates.Single(c => c.Id == removed.Id.ToString()).Excluded.Should().BeTrue();
        candidates.Single(c => c.Id == orphan.Id.ToString()).Document!.NewsOrganisationId.Should().BeNull();
        _mocker.GetMock<ITvShowRepository>().Verify(r => r.GetTvShow(removed.TvShowId), Times.Never);
    }
}
