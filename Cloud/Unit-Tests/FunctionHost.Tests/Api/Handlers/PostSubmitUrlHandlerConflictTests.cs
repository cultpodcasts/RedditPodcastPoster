using System.Net;
using System.Security.Claims;
using System.Text.Json;
using FluentAssertions;
using Microsoft.Azure.Functions.Worker.Http;
using Moq;
using Moq.AutoMock;
using Api.Handlers;
using Api.Handlers.SubmitUrl;
using Api.Models;
using RedditPodcastPoster.UrlSubmission.Categorisation;
using RedditPodcastPoster.UrlSubmission.Models;
using Api.Services.SubmitUrl;
using RedditPodcastPoster.Auth0.Models;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using Xunit;
using FunctionHost.Tests.Api;

namespace FunctionHost.Tests.Api.Handlers;

public class PostSubmitUrlHandlerConflictTests
{
    private readonly DomainTestFixture _fixture = new();
    private readonly AutoMocker _mocker = new();
    private SubmitUrlResult _serviceResult = new(SubmitUrlStatus.Failed);

    public PostSubmitUrlHandlerConflictTests()
    {
        _mocker.GetMock<ISubmitUrlService>()
            .Setup(s => s.SubmitAsync(It.IsAny<SubmitUrlRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => _serviceResult);
    }

    [Fact(DisplayName =
        "When a submit would create an item whose name is a live redirect source, the handler returns 409 naming the " +
        "redirect key and target (not retryable), the same body shape as the news-show create (#1792).")]
    public async Task redirect_conflict_returns_409_with_key_and_target()
    {
        // Arrange
        var refusal = new RedditPodcastPoster.UrlSubmission.Services.CatalogueNameRedirectRefusal(
            RedditPodcastPoster.UrlSubmission.Services.CatalogueParentNameOutcome.Blocked, "blocked", "tv/old", "new");
        _serviceResult = new SubmitUrlResult(
            SubmitUrlStatus.RedirectConflict,
            new SubmitResult(SubmitResultState.None, SubmitResultState.None, Rejected: true, NameRedirectRefusal: refusal),
            "blocked");
        var handler = _mocker.CreateInstance<PostSubmitUrlHandler>();
        var (req, _) = HttpTestHelpers.CreateRequestResponse("POST");

        // Act
        var result = await handler.Handle(
            new HandlerContext(req.Object, null),
            new SubmitUrlRequest { Url = new Uri("https://example.com/a") },
            CancellationToken.None);

        // Assert
        result.StatusCode.Should().Be(HttpStatusCode.Conflict);
        result.Body.Position = 0;
        using var reader = new StreamReader(result.Body, leaveOpen: true);
        using var doc = JsonDocument.Parse(await reader.ReadToEndAsync());
        doc.RootElement.GetProperty("message").GetString().Should().Be("blocked");
        doc.RootElement.GetProperty("retryable").GetBoolean().Should().BeFalse();
        doc.RootElement.GetProperty("redirectKey").GetString().Should().Be("tv/old");
        doc.RootElement.GetProperty("redirectTarget").GetString().Should().Be("new");
    }

    [Fact(DisplayName =
        "When a submit would create a film whose name another film holds, the handler returns 409 with the message and " +
        "that film's id and name (not retryable).")]
    public async Task film_name_conflict_returns_409_with_the_holding_film()
    {
        // Arrange
        var conflict = new FilmNameConflict(_fixture.CreateGuid(), _fixture.CreateTitle());
        _serviceResult = new SubmitUrlResult(
            SubmitUrlStatus.FilmNameConflict,
            new SubmitResult(SubmitResultState.None, SubmitResultState.None, Rejected: true, FilmNameConflict: conflict),
            conflict.Message);
        var handler = _mocker.CreateInstance<PostSubmitUrlHandler>();
        var (req, _) = HttpTestHelpers.CreateRequestResponse("POST");

        // Act
        var result = await handler.Handle(
            new HandlerContext(req.Object, null),
            new SubmitUrlRequest { Url = new Uri("https://example.com/a") },
            CancellationToken.None);

        // Assert
        result.StatusCode.Should().Be(HttpStatusCode.Conflict);
        result.Body.Position = 0;
        using var reader = new StreamReader(result.Body, leaveOpen: true);
        using var doc = JsonDocument.Parse(await reader.ReadToEndAsync());
        doc.RootElement.GetProperty("message").GetString().Should().Be(conflict.Message);
        doc.RootElement.GetProperty("retryable").GetBoolean().Should().BeFalse();
        doc.RootElement.GetProperty("filmId").GetGuid().Should().Be(conflict.FilmId);
        doc.RootElement.GetProperty("filmName").GetString().Should().Be(conflict.FilmName);
    }

    [Fact(DisplayName =
        "When the redirect store could not be read, the submit handler returns 503 with retryable true, and nothing was written (#1792).")]
    public async Task redirect_check_unavailable_returns_503_retryable()
    {
        // Arrange
        _serviceResult = new SubmitUrlResult(SubmitUrlStatus.RedirectCheckUnavailable, Message: "retry shortly");
        var handler = _mocker.CreateInstance<PostSubmitUrlHandler>();
        var (req, _) = HttpTestHelpers.CreateRequestResponse("POST");

        // Act
        var result = await handler.Handle(
            new HandlerContext(req.Object, null),
            new SubmitUrlRequest { Url = new Uri("https://example.com/a") },
            CancellationToken.None);

        // Assert
        result.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
        result.Body.Position = 0;
        using var reader = new StreamReader(result.Body, leaveOpen: true);
        using var doc = JsonDocument.Parse(await reader.ReadToEndAsync());
        doc.RootElement.GetProperty("retryable").GetBoolean().Should().BeTrue();
        doc.RootElement.GetProperty("message").GetString().Should().Be("retry shortly");
    }

    [Fact(DisplayName =
        "When submit holds on a service-link conflict, the handler returns 200 with serviceLinkConflict naming the " +
        "stored episode, its podcast (#1484) and each stored and submitted link, so the site can ask overwrite or " +
        "create-new and link the stored episode (#1416).")]
    public async Task service_link_conflict_returns_200_with_prompt()
    {
        // Arrange
        var episodeId = _fixture.CreateGuid();
        var podcast = _fixture.CreatePodcast();
        var title = _fixture.CreateTitle();
        var storedUrl = _fixture.DefaultSpotifyUrl(_fixture.CreateSpotifyId());
        var submittedUrl = _fixture.DefaultSpotifyUrl(_fixture.CreateSpotifyId());
        var hold = new ServiceLinkConflictHold(
            episodeId,
            title,
            DomainTestFixture.UtcAtTime(-1, _fixture.CreateNonMidnightTimeOfDay()),
            [new ServiceLinkConflictLink("spotify", storedUrl, submittedUrl)]);
        _serviceResult = new SubmitUrlResult(
            SubmitUrlStatus.ServiceLinkConflictDecisionRequired,
            new SubmitResult(SubmitResultState.None, SubmitResultState.None, Podcast: podcast,
                ServiceLinkConflict: hold));
        var handler = _mocker.CreateInstance<PostSubmitUrlHandler>();
        var (req, _) = HttpTestHelpers.CreateRequestResponse("POST");

        // Act
        var result = await handler.Handle(
            new HandlerContext(req.Object, null),
            new SubmitUrlRequest { Url = submittedUrl },
            CancellationToken.None);

        // Assert
        result.StatusCode.Should().Be(HttpStatusCode.OK);
        result.Body.Position = 0;
        using var reader = new StreamReader(result.Body, leaveOpen: true);
        using var doc = JsonDocument.Parse(await reader.ReadToEndAsync());
        var conflict = doc.RootElement.GetProperty("serviceLinkConflict");
        conflict.GetProperty("episodeId").GetGuid().Should().Be(episodeId);
        conflict.GetProperty("podcastId").GetGuid().Should().Be(podcast.Id);
        conflict.GetProperty("episodeTitle").GetString().Should().Be(title);
        var link = conflict.GetProperty("links").EnumerateArray().Should().ContainSingle().Subject;
        link.GetProperty("service").GetString().Should().Be("spotify");
        link.GetProperty("storedUrl").GetString().Should().Be(storedUrl.ToString());
        link.GetProperty("submittedUrl").GetString().Should().Be(submittedUrl.ToString());
        (doc.RootElement.TryGetProperty("success", out var success) && success.ValueKind != JsonValueKind.Null)
            .Should().BeFalse("nothing was written, so this is not a success");
    }

    [Fact(DisplayName =
        "When an overwrite split the stored links off into a new episode, the success reply carries " +
        "splitOffEpisodeId alongside episodeId, so the site can point the curator at the hidden split-off (#1484).")]
    public async Task overwrite_success_returns_split_off_episode_id()
    {
        // Arrange
        var podcast = _fixture.CreatePodcast();
        var episode = _fixture.CreateEpisode();
        var splitOff = _fixture.CreateEpisode();
        _serviceResult = new SubmitUrlResult(
            SubmitUrlStatus.Ok,
            new SubmitResult(SubmitResultState.Enriched, SubmitResultState.None, Episode: episode, Podcast: podcast,
                SplitOffEpisode: splitOff));
        var handler = _mocker.CreateInstance<PostSubmitUrlHandler>();
        var (req, _) = HttpTestHelpers.CreateRequestResponse("POST");

        // Act
        var result = await handler.Handle(
            new HandlerContext(req.Object, null),
            new SubmitUrlRequest { Url = _fixture.DefaultSpotifyUrl(_fixture.CreateSpotifyId()) },
            CancellationToken.None);

        // Assert
        result.StatusCode.Should().Be(HttpStatusCode.OK);
        result.Body.Position = 0;
        using var reader = new StreamReader(result.Body, leaveOpen: true);
        using var doc = JsonDocument.Parse(await reader.ReadToEndAsync());
        var success = doc.RootElement.GetProperty("success");
        success.GetProperty("episodeId").GetGuid().Should().Be(episode.Id);
        success.GetProperty("splitOffEpisodeId").GetGuid().Should().Be(splitOff.Id);
    }

    [Fact(DisplayName = "PostSubmitUrlHandler maps Conflict to 409 with the ambiguous podcast id list.")]
    public async Task conflict_returns_409_uuid_array()
    {
        // Arrange
        var firstId = _fixture.CreateGuid();
        var secondId = _fixture.CreateGuid();
        _serviceResult = new SubmitUrlResult(SubmitUrlStatus.Conflict, AmbiguousPodcasts: [firstId, secondId]);
        var handler = _mocker.CreateInstance<PostSubmitUrlHandler>();
        var (req, _) = HttpTestHelpers.CreateRequestResponse("POST");

        // Act
        var result = await handler.Handle(
            new HandlerContext(req.Object, null),
            new SubmitUrlRequest { Url = new Uri($"https://example.com/{_fixture.Create<string>()}") },
            CancellationToken.None);

        // Assert
        result.StatusCode.Should().Be(HttpStatusCode.Conflict);
        result.Body.Position = 0;
        using var reader = new StreamReader(result.Body, leaveOpen: true);
        using var doc = JsonDocument.Parse(await reader.ReadToEndAsync());
        doc.RootElement.ValueKind.Should().Be(JsonValueKind.Array);
        var ids = doc.RootElement.EnumerateArray().Select(e => e.GetGuid()).ToArray();
        ids.Should().BeEquivalentTo([firstId, secondId]);
    }

    [Fact(DisplayName =
        "When the submit service reports a missing podcast, the handler returns HTTP 404.")]
    public async Task podcast_not_found_returns_404()
    {
        // Arrange
        _serviceResult = new SubmitUrlResult(SubmitUrlStatus.PodcastNotFound, Message: _fixture.Create<string>());
        var handler = _mocker.CreateInstance<PostSubmitUrlHandler>();
        var (req, _) = HttpTestHelpers.CreateRequestResponse("POST");

        // Act
        var result = await handler.Handle(
            new HandlerContext(req.Object, null),
            new SubmitUrlRequest { Url = new Uri($"https://example.com/{_fixture.Create<string>()}") },
            CancellationToken.None);

        // Assert
        result.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact(DisplayName =
        "When a TvShow name is ambiguous, the handler returns 409 with content kind TvShowEpisode, the parent name, and the parent ids.")]
    public async Task ambiguous_tv_show_returns_409_with_kind_and_parent_name()
    {
        // Arrange
        var parentName = _fixture.CreateTitle();
        var firstId = _fixture.CreateGuid();
        var secondId = _fixture.CreateGuid();
        _serviceResult = new SubmitUrlResult(
            SubmitUrlStatus.Conflict,
            AmbiguousPodcasts: [firstId, secondId],
            ContentKind: SubmitClassification.TvShowEpisode,
            ParentName: parentName);
        var handler = _mocker.CreateInstance<PostSubmitUrlHandler>();
        var (req, _) = HttpTestHelpers.CreateRequestResponse("POST");

        // Act
        var result = await handler.Handle(
            new HandlerContext(req.Object, null),
            new SubmitUrlRequest { Url = new Uri($"https://example.com/{_fixture.Create<string>()}") },
            CancellationToken.None);

        // Assert
        result.StatusCode.Should().Be(HttpStatusCode.Conflict);
        result.Body.Position = 0;
        using var reader = new StreamReader(result.Body, leaveOpen: true);
        using var doc = JsonDocument.Parse(await reader.ReadToEndAsync());
        doc.RootElement.GetProperty("contentKind").GetString().Should().Be(SubmitClassification.TvShowEpisode);
        doc.RootElement.GetProperty("parentName").GetString().Should().Be(parentName);
        var ids = doc.RootElement.GetProperty("parentIds").EnumerateArray().Select(e => e.GetGuid()).ToArray();
        ids.Should().BeEquivalentTo([firstId, secondId]);
    }

    [Fact(DisplayName =
        "When submit rejects a URL, the handler returns 400 with the content kind so the client can tell a reject from success.")]
    public async Task rejected_submit_returns_400_with_content_kind()
    {
        // Arrange
        _serviceResult = new SubmitUrlResult(
            SubmitUrlStatus.Rejected,
            new SubmitResult(
                SubmitResultState.None,
                SubmitResultState.None,
                ContentKind: SubmitClassification.Episode,
                Rejected: true));
        var handler = _mocker.CreateInstance<PostSubmitUrlHandler>();
        var (req, _) = HttpTestHelpers.CreateRequestResponse("POST");

        // Act
        var result = await handler.Handle(
            new HandlerContext(req.Object, null),
            new SubmitUrlRequest { Url = new Uri($"https://example.com/{_fixture.Create<string>()}") },
            CancellationToken.None);

        // Assert
        result.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        result.Body.Position = 0;
        using var reader = new StreamReader(result.Body, leaveOpen: true);
        using var doc = JsonDocument.Parse(await reader.ReadToEndAsync());
        doc.RootElement.GetProperty("contentKind").GetString().Should().Be(SubmitClassification.Episode);
        doc.RootElement.GetProperty("rejected").GetBoolean().Should().BeTrue();
        doc.RootElement.TryGetProperty("message", out _).Should().BeFalse();
    }

    [Fact(DisplayName =
        "When submit rejects a BBC News page, the handler returns 400 with rejected true and the rejection message, " +
        "so the website can show why and where to submit instead (#1211 G5).")]
    public async Task rejected_bbc_news_submit_returns_400_with_message()
    {
        // Arrange
        _serviceResult = new SubmitUrlResult(
            SubmitUrlStatus.Rejected,
            new SubmitResult(
                SubmitResultState.None,
                SubmitResultState.None,
                ContentKind: SubmitClassification.NewsReport,
                Rejected: true,
                RejectionMessage: BbcNewsSubmitRejection.Message));
        var handler = _mocker.CreateInstance<PostSubmitUrlHandler>();
        var (req, _) = HttpTestHelpers.CreateRequestResponse("POST");

        // Act
        var result = await handler.Handle(
            new HandlerContext(req.Object, null),
            new SubmitUrlRequest { Url = new Uri($"https://www.bbc.co.uk/news/{_fixture.CreateGuid():N}") },
            CancellationToken.None);

        // Assert
        result.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        result.Body.Position = 0;
        using var reader = new StreamReader(result.Body, leaveOpen: true);
        using var doc = JsonDocument.Parse(await reader.ReadToEndAsync());
        doc.RootElement.GetProperty("rejected").GetBoolean().Should().BeTrue();
        doc.RootElement.GetProperty("contentKind").GetString().Should().Be(SubmitClassification.NewsReport);
        doc.RootElement.GetProperty("message").GetString().Should().Be(BbcNewsSubmitRejection.Message);
    }

    [Fact(DisplayName =
        "When submit needs a curator, the handler returns 422 with the content kind so the client can tell a hold from success.")]
    public async Task curator_hold_returns_422_with_content_kind()
    {
        // Arrange
        _serviceResult = new SubmitUrlResult(
            SubmitUrlStatus.RequiresCurator,
            new SubmitResult(
                SubmitResultState.None,
                SubmitResultState.None,
                ContentKind: SubmitClassification.Episode,
                RequiresCurator: true));
        var handler = _mocker.CreateInstance<PostSubmitUrlHandler>();
        var (req, _) = HttpTestHelpers.CreateRequestResponse("POST");

        // Act
        var result = await handler.Handle(
            new HandlerContext(req.Object, null),
            new SubmitUrlRequest { Url = new Uri($"https://example.com/{_fixture.Create<string>()}") },
            CancellationToken.None);

        // Assert
        result.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        result.Body.Position = 0;
        using var reader = new StreamReader(result.Body, leaveOpen: true);
        using var doc = JsonDocument.Parse(await reader.ReadToEndAsync());
        doc.RootElement.GetProperty("contentKind").GetString().Should().Be(SubmitClassification.Episode);
        doc.RootElement.GetProperty("requiresCurator").GetBoolean().Should().BeTrue();
    }

    [Theory(DisplayName =
        "The handler lets only a caller with the curate scope resolve a service-link conflict; a submit-scope " +
        "caller is flagged as unable to, whatever the body says (#1416).")]
    [InlineData("curate", true)]
    [InlineData("submit", false)]
    public async Task only_curate_scope_resolves_service_link_conflicts(string scope, bool expected)
    {
        // Arrange
        SubmitUrlRequest? passed = null;
        _mocker.GetMock<ISubmitUrlService>()
            .Setup(s => s.SubmitAsync(It.IsAny<SubmitUrlRequest>(), It.IsAny<CancellationToken>()))
            .Callback((SubmitUrlRequest r, CancellationToken _) => passed = r)
            .ReturnsAsync(new SubmitUrlResult(SubmitUrlStatus.Failed));
        var handler = _mocker.CreateInstance<PostSubmitUrlHandler>();
        var (req, _) = HttpTestHelpers.CreateRequestResponse("POST");
        var principal = new ClientPrincipal
        {
            Claims =
            [
                new ClientPrincipalClaim { Type = "permissions", Value = scope },
                new ClientPrincipalClaim { Type = ClaimTypes.NameIdentifier, Value = _fixture.CreateTitle() }
            ]
        };

        // Act
        await handler.Handle(
            new HandlerContext(req.Object, principal),
            new SubmitUrlRequest
            {
                Url = _fixture.DefaultSpotifyUrl(_fixture.CreateSpotifyId()),
                ServiceLinkConflictDecision = "overwrite"
            },
            CancellationToken.None);

        // Assert
        passed!.CanResolveServiceLinkConflict.Should().Be(expected);
    }
}
