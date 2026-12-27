using System.Net;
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
        _ctx.Setup(c => c.Json(It.IsAny<HttpStatusCode>(), It.IsAny<object>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((HttpStatusCode _, object _, CancellationToken _) => null!);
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
        _service.Setup(s => s.CreateAsync(It.IsAny<NewsShowCreateCommand>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new NewsShowCreateResult(NewsShowCreateStatus.Accepted, showId, showName, orgId, orgName));
        await sut.Handle(_ctx.Object, new NewsShowCreateCommand(), CancellationToken.None);

        _service.Setup(s => s.CreateAsync(It.IsAny<NewsShowCreateCommand>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new NewsShowCreateResult(NewsShowCreateStatus.OrganisationNotFound, Error: "missing"));
        await sut.Handle(_ctx.Object, new NewsShowCreateCommand(), CancellationToken.None);

        _service.Setup(s => s.CreateAsync(It.IsAny<NewsShowCreateCommand>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new NewsShowCreateResult(NewsShowCreateStatus.Conflict, showId, showName, orgId, orgName, "duplicate"));
        await sut.Handle(_ctx.Object, new NewsShowCreateCommand(), CancellationToken.None);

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
        "POST newsshow maps RedirectConflict to 409 with message, redirectKey and redirectTarget (retryable false), and RedirectCheckUnavailable to 503 with message and retryable true; both write nothing (#1768).")]
    public async Task create_handler_maps_redirect_conflict_and_unavailable()
    {
        // Arrange
        var message = _fixture.Create<string>();
        var key = $"newsshow/{_fixture.CreateTitle()}";
        var target = _fixture.CreateTitle();
        object? conflictBody = null;
        HttpStatusCode? status = null;
        object? unavailableBody = null;
        _ctx.Setup(c => c.Conflict(It.IsAny<object>(), It.IsAny<CancellationToken>()))
            .Callback<object, CancellationToken>((body, _) => conflictBody = body)
            .ReturnsAsync((object _, CancellationToken _) => null!);
        _ctx.Setup(c => c.Json(It.IsAny<HttpStatusCode>(), It.IsAny<object>(), It.IsAny<CancellationToken>()))
            .Callback<HttpStatusCode, object, CancellationToken>((s, body, _) =>
            {
                status = s;
                unavailableBody = body;
            })
            .ReturnsAsync((HttpStatusCode _, object _, CancellationToken _) => null!);
        var sut = _mocker.CreateInstance<PostNewsShowCreateHandler>();

        // Act
        _service.Setup(s => s.CreateAsync(It.IsAny<NewsShowCreateCommand>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new NewsShowCreateResult(
                NewsShowCreateStatus.RedirectConflict, Error: message, RedirectKey: key, RedirectTarget: target));
        await sut.Handle(_ctx.Object, new NewsShowCreateCommand(), CancellationToken.None);

        _service.Setup(s => s.CreateAsync(It.IsAny<NewsShowCreateCommand>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new NewsShowCreateResult(NewsShowCreateStatus.RedirectCheckUnavailable, Error: message));
        await sut.Handle(_ctx.Object, new NewsShowCreateCommand(), CancellationToken.None);

        // Assert
        conflictBody.Should().BeEquivalentTo(
            new { message, retryable = false, redirectKey = key, redirectTarget = target });
        status.Should().Be(HttpStatusCode.ServiceUnavailable);
        unavailableBody.Should().BeEquivalentTo(new { message, retryable = true });
        _ctx.Verify(c => c.Accepted(It.IsAny<object>(), It.IsAny<CancellationToken>()), Times.Never);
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

    [Fact(DisplayName =
        "POST newsshow maps Busy to 409 with message and retryable true, BadRequest to 400 with the service's message, and Failed to 500, writing nothing the client must GET.")]
    public async Task create_handler_maps_busy_bad_request_and_failed()
    {
        // Arrange
        var message = _fixture.Create<string>();
        object? busyBody = null;
        object? badRequestBody = null;
        _ctx.Setup(c => c.Conflict(It.IsAny<object>(), It.IsAny<CancellationToken>()))
            .Callback<object, CancellationToken>((body, _) => busyBody = body)
            .ReturnsAsync((object _, CancellationToken _) => null!);
        _ctx.Setup(c => c.BadRequest(It.IsAny<object>(), It.IsAny<CancellationToken>()))
            .Callback<object, CancellationToken>((body, _) => badRequestBody = body)
            .ReturnsAsync((object _, CancellationToken _) => null!);
        var sut = _mocker.CreateInstance<PostNewsShowCreateHandler>();

        // Act
        _service.Setup(s => s.CreateAsync(It.IsAny<NewsShowCreateCommand>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new NewsShowCreateResult(NewsShowCreateStatus.Busy, Error: message));
        await sut.Handle(_ctx.Object, new NewsShowCreateCommand(), CancellationToken.None);

        _service.Setup(s => s.CreateAsync(It.IsAny<NewsShowCreateCommand>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new NewsShowCreateResult(NewsShowCreateStatus.BadRequest, Error: message));
        await sut.Handle(_ctx.Object, new NewsShowCreateCommand(), CancellationToken.None);

        _service.Setup(s => s.CreateAsync(It.IsAny<NewsShowCreateCommand>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new NewsShowCreateResult(NewsShowCreateStatus.Failed));
        await sut.Handle(_ctx.Object, new NewsShowCreateCommand(), CancellationToken.None);

        // Assert
        busyBody.Should().BeEquivalentTo(new { message, retryable = true });
        badRequestBody.Should().BeOfType<ApiErrorResponse>();
        _ctx.Verify(c => c.BadRequest(It.IsAny<ApiErrorResponse>(), It.IsAny<CancellationToken>()), Times.Once);
        _ctx.Verify(c => c.InternalError(It.IsAny<ApiErrorResponse>(), It.IsAny<CancellationToken>()), Times.Once);
        _ctx.Verify(c => c.Accepted(It.IsAny<object>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact(DisplayName =
        "PATCH newsshow maps BadRequest to 400 with the refusal code when there is one and without it when there is not.")]
    public async Task patch_handler_maps_bad_request_with_and_without_code()
    {
        // Arrange
        var showId = _fixture.CreateGuid();
        var message = _fixture.Create<string>();
        var code = _fixture.Create<string>();
        var bodies = new List<object>();
        _ctx.Setup(c => c.BadRequest(It.IsAny<object>(), It.IsAny<CancellationToken>()))
            .Callback<object, CancellationToken>((body, _) => bodies.Add(body))
            .ReturnsAsync((object _, CancellationToken _) => null!);
        var sut = _mocker.CreateInstance<PostNewsShowHandler>();
        var wrapper = new NewsShowChangeRequestWrapper(showId, new global::Api.Models.NewsShowChangeRequest());

        // Act
        _service.Setup(s => s.UpdateAsync(It.IsAny<NewsShowChangeRequestWrapper>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new NewsShowUpdateResult(NewsShowUpdateStatus.BadRequest, message, Code: code));
        await sut.Handle(_ctx.Object, wrapper, CancellationToken.None);

        _service.Setup(s => s.UpdateAsync(It.IsAny<NewsShowChangeRequestWrapper>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new NewsShowUpdateResult(NewsShowUpdateStatus.BadRequest, message));
        await sut.Handle(_ctx.Object, wrapper, CancellationToken.None);

        // Assert
        bodies.Should().HaveCount(2);
        bodies[0].Should().BeEquivalentTo(new { message, code });
        bodies[1].Should().BeEquivalentTo(new { message });
    }

    [Fact(DisplayName =
        "PATCH newsshow maps ServiceUnavailable to 503 with message, code and retryable true, Conflict to 409 with the conflicting ids, and Failed to 500.")]
    public async Task patch_handler_maps_service_unavailable_conflict_and_failed()
    {
        // Arrange
        var showId = _fixture.CreateGuid();
        var message = _fixture.Create<string>();
        var code = _fixture.Create<string>();
        var conflictingIds = new[] { _fixture.CreateGuid(), _fixture.CreateGuid() };
        HttpStatusCode? status = null;
        object? unavailableBody = null;
        object? conflictBody = null;
        _ctx.Setup(c => c.Json(It.IsAny<HttpStatusCode>(), It.IsAny<object>(), It.IsAny<CancellationToken>()))
            .Callback<HttpStatusCode, object, CancellationToken>((s, body, _) =>
            {
                status = s;
                unavailableBody = body;
            })
            .ReturnsAsync((HttpStatusCode _, object _, CancellationToken _) => null!);
        _ctx.Setup(c => c.Conflict(It.IsAny<object>(), It.IsAny<CancellationToken>()))
            .Callback<object, CancellationToken>((body, _) => conflictBody = body)
            .ReturnsAsync((object _, CancellationToken _) => null!);
        var sut = _mocker.CreateInstance<PostNewsShowHandler>();
        var wrapper = new NewsShowChangeRequestWrapper(showId, new global::Api.Models.NewsShowChangeRequest());

        // Act
        _service.Setup(s => s.UpdateAsync(It.IsAny<NewsShowChangeRequestWrapper>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new NewsShowUpdateResult(NewsShowUpdateStatus.ServiceUnavailable, message, Code: code));
        await sut.Handle(_ctx.Object, wrapper, CancellationToken.None);

        _service.Setup(s => s.UpdateAsync(It.IsAny<NewsShowChangeRequestWrapper>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new NewsShowUpdateResult(NewsShowUpdateStatus.Conflict, message, conflictingIds));
        await sut.Handle(_ctx.Object, wrapper, CancellationToken.None);

        _service.Setup(s => s.UpdateAsync(It.IsAny<NewsShowChangeRequestWrapper>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new NewsShowUpdateResult(NewsShowUpdateStatus.Failed));
        await sut.Handle(_ctx.Object, wrapper, CancellationToken.None);

        // Assert
        status.Should().Be(HttpStatusCode.ServiceUnavailable);
        unavailableBody.Should().BeEquivalentTo(new { message, code, retryable = true });
        conflictBody.Should().BeEquivalentTo(new { message, ids = conflictingIds });
        _ctx.Verify(c => c.InternalError(It.IsAny<ApiErrorResponse>(), It.IsAny<CancellationToken>()), Times.Once);
        _ctx.Verify(c => c.Accepted(), Times.Never);
    }

    [Fact(DisplayName =
        "GET newsshow/{identifier} returns 200 with a NewsShowDto mapping the organisation, name and additional YouTube channels when the show is found, and 404 when it is not.")]
    public async Task get_handler_maps_found_to_dto_and_not_found_to_404()
    {
        // Arrange
        var orgId = _fixture.CreateGuid();
        var orgName = _fixture.CreateTitle();
        var extraChannel = _fixture.CreateYouTubeChannelId();
        var extraPlaylist = _fixture.Create<string>();
        var show = new NewsShow(_fixture.CreateTitle())
        {
            Id = _fixture.CreateGuid(),
            NewsOrganisationId = orgId,
            NewsOrganisationName = orgName,
            AdditionalYouTubeChannels = [new AdditionalYouTubeChannel { YouTubeChannelId = extraChannel, YouTubePlaylistId = extraPlaylist }]
        };
        NewsShowDto? okBody = null;
        _ctx.Setup(c => c.Ok(It.IsAny<object>(), It.IsAny<CancellationToken>()))
            .Callback<object, CancellationToken>((body, _) => okBody = body as NewsShowDto)
            .ReturnsAsync((object _, CancellationToken _) => null!);
        var sut = _mocker.CreateInstance<GetNewsShowHandler>();

        // Act
        _service.Setup(s => s.GetAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new NewsShowGetResult(NewsShowGetStatus.Found, show));
        await sut.Handle(_ctx.Object, show.Id.ToString(), CancellationToken.None);

        _service.Setup(s => s.GetAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new NewsShowGetResult(NewsShowGetStatus.NotFound));
        await sut.Handle(_ctx.Object, show.Id.ToString(), CancellationToken.None);

        // Assert
        okBody.Should().NotBeNull();
        okBody!.Id.Should().Be(show.Id);
        okBody.Name.Should().Be(show.Name);
        okBody.NewsOrganisationId.Should().Be(orgId);
        okBody.NewsOrganisationName.Should().Be(orgName);
        okBody.AdditionalYouTubeChannelIds.Should().Equal(extraChannel);
        okBody.AdditionalYouTubeChannels.Should().ContainSingle()
            .Which.Should().BeEquivalentTo(new AdditionalYouTubeChannelDto
            {
                YouTubeChannelId = extraChannel,
                YouTubePlaylistId = extraPlaylist
            });
        _ctx.Verify(c => c.NotFound(It.IsAny<ApiErrorResponse>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact(DisplayName =
        "GET newsshow/{identifier} returns 409 whose body is the list of ambiguous ids when several shows share the name, a 409 error body when the conflict has no ids, and 500 when the lookup failed.")]
    public async Task get_handler_maps_conflict_and_failed()
    {
        // Arrange
        var ambiguousIds = new[] { _fixture.CreateGuid(), _fixture.CreateGuid() };
        var conflictBodies = new List<object>();
        _ctx.Setup(c => c.Conflict(It.IsAny<object>(), It.IsAny<CancellationToken>()))
            .Callback<object, CancellationToken>((body, _) => conflictBodies.Add(body))
            .ReturnsAsync((object _, CancellationToken _) => null!);
        var sut = _mocker.CreateInstance<GetNewsShowHandler>();
        var identifier = _fixture.CreateTitle();

        // Act
        _service.Setup(s => s.GetAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new NewsShowGetResult(NewsShowGetStatus.Conflict, AmbiguousIds: ambiguousIds));
        await sut.Handle(_ctx.Object, identifier, CancellationToken.None);

        _service.Setup(s => s.GetAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new NewsShowGetResult(NewsShowGetStatus.Conflict));
        await sut.Handle(_ctx.Object, identifier, CancellationToken.None);

        _service.Setup(s => s.GetAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new NewsShowGetResult(NewsShowGetStatus.Failed));
        await sut.Handle(_ctx.Object, identifier, CancellationToken.None);

        // Assert
        conflictBodies.Should().HaveCount(2);
        conflictBodies[0].Should().BeEquivalentTo(ambiguousIds);
        conflictBodies[1].Should().BeOfType<ApiErrorResponse>();
        _ctx.Verify(c => c.InternalError(It.IsAny<ApiErrorResponse>(), It.IsAny<CancellationToken>()), Times.Once);
    }
}