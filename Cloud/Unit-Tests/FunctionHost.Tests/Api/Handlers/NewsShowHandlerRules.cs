using Api.Dtos;
using Api.Handlers;
using Api.Handlers.News;
using Api.Models;
using Api.Services.News;
using FluentAssertions;
using Moq;
using Moq.AutoMock;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.Models.News;
using Xunit;

namespace FunctionHost.Tests.Api.Handlers;

/// <summary>#1642: HTTP status mapping and CQRS boundaries for NewsShow curator handlers.</summary>
public class NewsShowHandlerRules
{
    private readonly DomainTestFixture _fixture = new();
    private readonly AutoMocker _mocker = new();
    private readonly Mock<IHandlerContext> _ctx;
    private readonly Mock<INewsShowService> _service;

    public NewsShowHandlerRules()
    {
        _ctx = _mocker.GetMock<IHandlerContext>();
        _ctx.Setup(c => c.Ok(It.IsAny<object>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((object _, CancellationToken _) => null!);
        _ctx.Setup(c => c.Accepted(It.IsAny<object>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((object _, CancellationToken _) => null!);
        _ctx.Setup(c => c.NotFound(It.IsAny<object>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((object _, CancellationToken _) => null!);
        _ctx.Setup(c => c.BadRequest(It.IsAny<object>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((object _, CancellationToken _) => null!);
        _ctx.Setup(c => c.Conflict(It.IsAny<object>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((object _, CancellationToken _) => null!);
        _ctx.Setup(c => c.InternalError(It.IsAny<object>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((object _, CancellationToken _) => null!);
        _service = _mocker.GetMock<INewsShowService>();
    }

    [Fact(DisplayName =
        "POST newsshow returns 202 with NewsShowCreateResponse (CQRS command outcome, never NewsShowDto) on Accepted, 404 when org is missing, and 409 on name conflict.")]
    public async Task create_handler_maps_outcomes_with_cqrs_response()
    {
        // Arrange
        var showId = _fixture.CreateGuid();
        var orgId = _fixture.CreateGuid();
        var showName = _fixture.CreateTitle();
        var orgName = _fixture.CreateTitle();
        NewsShowCreateResponse? acceptedBody = null;
        _ctx.Setup(c => c.Accepted(It.IsAny<object>(), It.IsAny<CancellationToken>()))
            .Callback<object, CancellationToken>((body, _) => acceptedBody = body as NewsShowCreateResponse)
            .ReturnsAsync((object _, CancellationToken _) => null!);
        var sut = _mocker.CreateInstance<PostNewsShowCreateHandler>();

        // Act
        _service.Setup(s => s.CreateAsync(It.IsAny<NewsShowCreateRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new NewsShowCreateResult(NewsShowCreateStatus.Accepted, showId, showName, orgId, orgName));
        await sut.Handle(_ctx.Object, new NewsShowCreateRequest(), CancellationToken.None);

        _service.Setup(s => s.CreateAsync(It.IsAny<NewsShowCreateRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new NewsShowCreateResult(NewsShowCreateStatus.OrganisationNotFound, Error: "missing"));
        await sut.Handle(_ctx.Object, new NewsShowCreateRequest(), CancellationToken.None);

        _service.Setup(s => s.CreateAsync(It.IsAny<NewsShowCreateRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new NewsShowCreateResult(NewsShowCreateStatus.Conflict, showId, showName, orgId, orgName, "duplicate"));
        await sut.Handle(_ctx.Object, new NewsShowCreateRequest(), CancellationToken.None);

        // Assert
        acceptedBody.Should().NotBeNull();
        acceptedBody!.Id.Should().Be(showId);
        acceptedBody.Name.Should().Be(showName);
        acceptedBody.NewsOrganisationId.Should().Be(orgId);
        acceptedBody.NewsOrganisationName.Should().Be(orgName);
        _ctx.Verify(c => c.NotFound(It.IsAny<ApiErrorResponse>(), It.IsAny<CancellationToken>()), Times.Once);
        _ctx.Verify(c => c.Conflict(It.IsAny<NewsShowCreateResponse>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact(DisplayName =
        "PATCH newsshow returns an empty 202 Accepted on success (CQRS) and 404 when the show does not exist.")]
    public async Task patch_handler_returns_empty_202_on_accepted_and_404_on_not_found()
    {
        // Arrange
        var showId = _fixture.CreateGuid();
        var sut = _mocker.CreateInstance<PostNewsShowHandler>();

        // Act
        _service.Setup(s => s.UpdateAsync(It.IsAny<NewsShowChangeRequestWrapper>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new NewsShowUpdateResult(NewsShowUpdateStatus.Accepted));
        await sut.Handle(_ctx.Object, new NewsShowChangeRequestWrapper(showId, new global::Api.Models.NewsShowChangeRequest()), CancellationToken.None);

        _service.Setup(s => s.UpdateAsync(It.IsAny<NewsShowChangeRequestWrapper>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new NewsShowUpdateResult(NewsShowUpdateStatus.NotFound));
        await sut.Handle(_ctx.Object, new NewsShowChangeRequestWrapper(showId, new global::Api.Models.NewsShowChangeRequest()), CancellationToken.None);

        // Assert
        _ctx.Verify(c => c.Accepted(), Times.Once);
        _ctx.Verify(c => c.NotFound(It.IsAny<object>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact(DisplayName =
        "GET newsorganisation/{id}/shows returns 200 with NewsShowDto[] when found and 404 when the organisation does not exist.")]
    public async Task list_org_shows_handler_maps_found_and_not_found()
    {
        // Arrange
        var orgId = _fixture.CreateGuid();
        var orgName = _fixture.CreateTitle();
        var show = new NewsShow(_fixture.CreateTitle())
        {
            Id = _fixture.CreateGuid(),
            NewsOrganisationId = orgId,
            NewsOrganisationName = orgName
        };
        NewsShowDto[]? okBody = null;
        _ctx.Setup(c => c.Ok(It.IsAny<object>(), It.IsAny<CancellationToken>()))
            .Callback<object, CancellationToken>((body, _) => okBody = body as NewsShowDto[])
            .ReturnsAsync((object _, CancellationToken _) => null!);
        var sut = _mocker.CreateInstance<GetNewsOrganisationShowsHandler>();

        // Act
        _service.Setup(s => s.ListByOrganisationAsync(orgId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new NewsShowListResult(NewsShowListStatus.Found, [show]));
        await sut.Handle(_ctx.Object, orgId, CancellationToken.None);

        _service.Setup(s => s.ListByOrganisationAsync(orgId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new NewsShowListResult(NewsShowListStatus.OrganisationNotFound));
        await sut.Handle(_ctx.Object, orgId, CancellationToken.None);

        // Assert
        okBody.Should().NotBeNull().And.ContainSingle();
        okBody![0].Id.Should().Be(show.Id);
        okBody[0].NewsOrganisationId.Should().Be(orgId);
        okBody[0].NewsOrganisationName.Should().Be(orgName);
        _ctx.Verify(c => c.NotFound(It.IsAny<ApiErrorResponse>(), It.IsAny<CancellationToken>()), Times.Once);
    }
}
