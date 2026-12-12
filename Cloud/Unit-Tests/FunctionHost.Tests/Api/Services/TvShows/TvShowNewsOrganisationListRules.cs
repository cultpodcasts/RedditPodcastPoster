using System.Linq.Expressions;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Moq.AutoMock;
using Api.Dtos.Extensions;
using Api.Models;
using Api.Services.TvShows;
using RedditPodcastPoster.Catalogue.Identity;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.Models.News;
using RedditPodcastPoster.Models.TvShows;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using Xunit;

namespace FunctionHost.Tests.Api.Services.TvShows;

/// <summary>The hub lookup of a news organisation's TV shows by the belongs-to-news-org facet (#1414).</summary>
public class TvShowNewsOrganisationListRules
{
    private readonly DomainTestFixture _fixture = new();
    private readonly AutoMocker _mocker = new();
    private readonly SearchCleanupMock _search = new();
    private readonly List<TvShow> _shows = [];

    public TvShowNewsOrganisationListRules()
    {
        _mocker.Use(NullLogger<TvShowService>.Instance);
        _mocker.Use(_search.Cleanup);
        _mocker.GetMock<ITvShowRepository>()
            .Setup(r => r.GetAllBy(It.IsAny<Expression<Func<TvShow, bool>>>()))
            .Returns((Expression<Func<TvShow, bool>> p) => _shows.Where(p.Compile()).ToAsyncEnumerable());
    }

    private Guid OrganisationExists()
    {
        var id = _fixture.CreateGuid();
        _mocker.GetMock<INewsOrganisationRepository>()
            .Setup(r => r.GetNewsOrganisation(id))
            .ReturnsAsync(new NewsOrganisation("Synthetic News") { Id = id });
        return id;
    }

    private TvShow Show(string name, Guid? facet)
    {
        var show = new TvShow(name) { Id = _fixture.CreateGuid(), NewsOrganisationId = facet };
        _shows.Add(show);
        return show;
    }

    [Fact(DisplayName =
        "Listing an organisation's TV shows returns only the shows whose facet is that organisation, by name, and leaves out unattached shows and other organisations' shows.")]
    public async Task lists_only_shows_with_the_facet_by_name()
    {
        // Arrange
        var organisation = OrganisationExists();
        Show("Zeta Programme", organisation);
        Show("alpha Programme", organisation);
        Show("Unattached Programme", null);
        Show("Other Org Programme", _fixture.CreateGuid());
        var sut = _mocker.CreateInstance<TvShowService>();

        // Act
        var result = await sut.ListByNewsOrganisationAsync(organisation, CancellationToken.None);

        // Assert
        result.Status.Should().Be(TvShowListStatus.Found);
        result.Shows!.Select(s => s.Name).Should().Equal("alpha Programme", "Zeta Programme");
    }

    [Fact(DisplayName =
        "Listing the TV shows of an organisation that does not exist reports OrganisationNotFound, not an empty list, so a bad id is not mistaken for an organisation with no shows.")]
    public async Task unknown_organisation_is_not_found()
    {
        // Arrange
        var sut = _mocker.CreateInstance<TvShowService>();

        // Act
        var result = await sut.ListByNewsOrganisationAsync(_fixture.CreateGuid(), CancellationToken.None);

        // Assert
        result.Status.Should().Be(TvShowListStatus.OrganisationNotFound);
        result.Shows.Should().BeNull();
    }

    [Fact(DisplayName =
        "A TV show's DTO carries its belongs-to-news-org facet, and omits it when the show belongs to none.")]
    public void dto_carries_the_facet()
    {
        // Arrange
        var organisation = _fixture.CreateGuid();
        var attached = new TvShow("Synthetic Attached") { NewsOrganisationId = organisation };
        var unattached = new TvShow("Synthetic Unattached");

        // Act
        var attachedDto = attached.ToDto();
        var unattachedDto = unattached.ToDto();

        // Assert
        attachedDto.NewsOrganisationId.Should().Be(organisation);
        unattachedDto.NewsOrganisationId.Should().BeNull();
    }
}
