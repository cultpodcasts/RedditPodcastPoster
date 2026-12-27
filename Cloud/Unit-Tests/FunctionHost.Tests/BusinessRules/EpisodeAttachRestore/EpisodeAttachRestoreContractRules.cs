using System.Net;
using System.Text.Json;
using FluentAssertions;
using Microsoft.Azure.Functions.Worker.Http;
using Microsoft.Extensions.Options;
using Moq;
using Moq.AutoMock;
using Api.Configuration;
using Api.Controllers;
using Api.Dtos.Extensions;
using Api.Factories;
using Api.Handlers;
using Api.Handlers.Episodes;
using Api.Models;
using Api.Services.Episodes;
using Azure.Diagnostics;
using RedditPodcastPoster.Auth0.Models;
using RedditPodcastPoster.Cloudflare.Clients;
using RedditPodcastPoster.Cloudflare.Models;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.Models.Episodes;
using RedditPodcastPoster.Models.Extensions;
using RedditPodcastPoster.Persistence.Providers;
using RedditPodcastPoster.UrlShortening.Configuration;
using RedditPodcastPoster.UrlShortening.Extensions;
using RedditPodcastPoster.UrlShortening.Services;
using FunctionHost.Tests.Api;
using Xunit;

namespace FunctionHost.Tests.BusinessRules.EpisodeAttachRestore;

public class EpisodeAttachRestoreContractRules
{
    private readonly DomainTestFixture _fixture = new();
    private readonly AutoMocker _mocker = new();

    private static async Task<string> ReadBodyAsync(HttpResponseData response)
    {
        response.Body.Position = 0;
        using var reader = new StreamReader(response.Body, leaveOpen: true);
        return await reader.ReadToEndAsync();
    }

    private EpisodeAttachRestoreCommand Command() =>
        new(_fixture.CreateGuid(), _fixture.CreateGuid(),
            new EpisodeAttachRestoreRequest(
                EpisodeAttachKind.YouTubeAlternate, EpisodeAttachTargetKind.NewsReport, _fixture.CreateGuid(),
                JsonSerializer.SerializeToElement(new { })));

    [Fact(DisplayName =
        "A successful undo is a 202 command outcome carrying only ids, name and the revert report, never the episode or target read model (CQRS, RPP #1876).")]
    public async Task accepted_body_is_a_command_outcome_without_a_read_model()
    {
        // Arrange
        var episodeId = _fixture.CreateGuid();
        var targetId = _fixture.CreateGuid();
        _mocker.GetMock<IEpisodeAttachRestoreService>()
            .Setup(s => s.RestoreAsync(It.IsAny<EpisodeAttachRestoreCommand>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new EpisodeAttachRestoreResult(
                EpisodeAttachRestoreStatus.Accepted, episodeId, targetId, _fixture.CreateTitle(),
                TargetReverted: true, UnrevertedTargetLinks: [ServiceKeys_Spotify]));
        var handler = _mocker.CreateInstance<PostEpisodeAttachRestoreHandler>();
        var (req, _) = HttpTestHelpers.CreateRequestResponse("POST");

        // Act
        var response = await handler.Handle(new HandlerContext(req.Object, null), Command(), CancellationToken.None);

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.Accepted);
        using var body = JsonDocument.Parse(await ReadBodyAsync(response));
        body.RootElement.EnumerateObject().Select(p => p.Name).Should().BeEquivalentTo(
            "episodeId", "targetId", "name", "failureIndexing", "targetReverted", "unrevertedTargetLinks",
            "unrevertedTargetSubjects");
        body.RootElement.GetProperty("episodeId").GetGuid().Should().Be(episodeId);
        body.RootElement.GetProperty("targetReverted").GetBoolean().Should().BeTrue();
    }

    private const string ServiceKeys_Spotify = "spotify";

    [Theory(DisplayName =
        "The undo handler maps the service statuses to 404, 400, 409 (with the refusal reason) and 500 (with failureIndexing), the same set as the attach routes (RPP #1876).")]
    [InlineData(EpisodeAttachRestoreStatus.NotFound, HttpStatusCode.NotFound)]
    [InlineData(EpisodeAttachRestoreStatus.BadRequest, HttpStatusCode.BadRequest)]
    [InlineData(EpisodeAttachRestoreStatus.Conflict, HttpStatusCode.Conflict)]
    [InlineData(EpisodeAttachRestoreStatus.Failed, HttpStatusCode.InternalServerError)]
    public async Task statuses_map_to_http(EpisodeAttachRestoreStatus status, HttpStatusCode expected)
    {
        // Arrange
        _mocker.GetMock<IEpisodeAttachRestoreService>()
            .Setup(s => s.RestoreAsync(It.IsAny<EpisodeAttachRestoreCommand>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new EpisodeAttachRestoreResult(
                status, Error: "why", Reason: EpisodeAttachRestoreReason.NotAttached,
                FailureIndexing: status == EpisodeAttachRestoreStatus.Failed));
        var handler = _mocker.CreateInstance<PostEpisodeAttachRestoreHandler>();
        var (req, _) = HttpTestHelpers.CreateRequestResponse("POST");

        // Act
        var response = await handler.Handle(new HandlerContext(req.Object, null), Command(), CancellationToken.None);

        // Assert
        response.StatusCode.Should().Be(expected);
    }

    [Fact(DisplayName =
        "The undo route is admin-only: a principal with only the curate scope gets 401 and the handler is never called, while an admin principal reaches the handler (RPP #1876).")]
    public async Task undo_route_requires_the_admin_scope()
    {
        // Arrange
        _mocker.Use(Options.Create(new HostingOptions { TestMode = false, UserRoles = [] }));
        _mocker.GetMock<IMemoryProbeOrchestrator>()
            .Setup(m => m.Start(It.IsAny<string>()))
            .Returns(Mock.Of<IMemoryProbeScope>());
        var factory = _mocker.GetMock<IClientPrincipalFactory>();
        var handler = _mocker.GetMock<IPostEpisodeAttachRestoreHandler>();
        handler.Setup(h => h.Handle(It.IsAny<IHandlerContext>(), It.IsAny<EpisodeAttachRestoreCommand>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync((IHandlerContext ctx, EpisodeAttachRestoreCommand _, CancellationToken _) => ctx.Accepted());
        var controller = _mocker.CreateInstance<EpisodeController>();
        var body = new global::Api.Dtos.EpisodeAttachRestoreRequest
        {
            AttachKind = "YouTubeAlternate",
            TargetKind = "NewsReport",
            TargetId = _fixture.CreateGuid(),
            Episode = JsonSerializer.SerializeToElement(new { })
        };

        // Act
        factory.Setup(f => f.CreateAsync(It.IsAny<HttpRequestData>()))
            .ReturnsAsync(Principal("curate"));
        var (curateReq, _) = HttpTestHelpers.CreateRequestResponse("POST");
        var curate = await controller.UndoAttach(
            curateReq.Object, _fixture.CreateGuid(), _fixture.CreateGuid(), null!, body, CancellationToken.None);
        handler.Invocations.Clear();
        factory.Setup(f => f.CreateAsync(It.IsAny<HttpRequestData>()))
            .ReturnsAsync(Principal("admin"));
        var (adminReq, _) = HttpTestHelpers.CreateRequestResponse("POST");
        var admin = await controller.UndoAttach(
            adminReq.Object, _fixture.CreateGuid(), _fixture.CreateGuid(), null!, body, CancellationToken.None);

        // Assert
        curate.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        admin.StatusCode.Should().Be(HttpStatusCode.Accepted);
        handler.Verify(h => h.Handle(It.IsAny<IHandlerContext>(), It.IsAny<EpisodeAttachRestoreCommand>(),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    private static ClientPrincipal Principal(string permission) =>
        new() { Claims = [new ClientPrincipalClaim { Type = "permissions", Value = permission }] };

    [Fact(DisplayName =
        "The undo body binds attachKind, targetKind, targetId and a dump-shaped episode row; the row stays raw JSON and deserialises with the persistence options, keeping UTC release and posted state (RPP #1876 / #1898).")]
    public void body_binds_and_the_dump_round_trips_with_persistence_options()
    {
        // Arrange
        var podcast = _fixture.CreatePodcast();
        var episode = _fixture.CreateStoredEpisodeWithYouTubeOnly(podcast);
        episode.Posted = true;
        var options = new JsonSerializerOptionsProvider().GetJsonSerializerOptions();
        var dump = JsonSerializer.Serialize(episode, options);
        var targetId = _fixture.CreateGuid();
        var json = $$"""{"attachKind":"YouTubeAlternate","targetKind":"NewsReport","targetId":"{{targetId}}","episode":{{dump}}}""";

        // Act
        var request = JsonSerializer.Deserialize<global::Api.Dtos.EpisodeAttachRestoreRequest>(json).ToModel();
        var restored = request!.Episode.Deserialize<Episode>(options)!;

        // Assert
        request.AttachKind.Should().Be(EpisodeAttachKind.YouTubeAlternate);
        request.TargetKind.Should().Be(EpisodeAttachTargetKind.NewsReport);
        request.TargetId.Should().Be(targetId);
        dump.Should().Contain("Z\"", "the dump writes every date-time as UTC with a trailing Z");
        restored.Id.Should().Be(episode.Id);
        restored.Posted.Should().BeTrue();
        restored.ReleaseUtc.Should().Be(episode.ReleaseUtc);
        restored.ReleaseUtc.Kind.Should().Be(DateTimeKind.Utc);
    }

    [Theory(DisplayName =
        "The undo body is rejected (null model, so 400) for an unknown kind, an attachKind and targetKind that do not belong together, an empty target, or a missing episode (RPP #1876).")]
    [InlineData("Bogus", "NewsReport", true, true)]
    [InlineData("YouTubeAlternate", "Bogus", true, true)]
    [InlineData("YouTubeAlternate", "TvShow", true, true)]
    [InlineData("FilmTrailer", "NewsReport", true, true)]
    [InlineData("TvShowTrailer", "Film", true, true)]
    [InlineData("YouTubeAlternate", "NewsReport", false, true)]
    [InlineData("YouTubeAlternate", "NewsReport", true, false)]
    public void invalid_bodies_are_rejected(string attachKind, string targetKind, bool hasTarget, bool hasEpisode)
    {
        // Arrange
        var request = new global::Api.Dtos.EpisodeAttachRestoreRequest
        {
            AttachKind = attachKind,
            TargetKind = targetKind,
            TargetId = hasTarget ? _fixture.CreateGuid() : Guid.Empty,
            Episode = hasEpisode ? JsonSerializer.SerializeToElement(new { }) : null
        };

        // Act
        var model = request.ToModel();

        // Assert
        model.Should().BeNull();
    }

    [Theory(DisplayName =
        "The undo body accepts exactly the valid kind pairs: an alternate on episode, TV episode, film or news report; a film trailer on a film; a TV show trailer on a TV show (RPP #1876).")]
    [InlineData("YouTubeAlternate", "Episode")]
    [InlineData("YouTubeAlternate", "TvShowEpisode")]
    [InlineData("YouTubeAlternate", "Film")]
    [InlineData("YouTubeAlternate", "NewsReport")]
    [InlineData("FilmTrailer", "Film")]
    [InlineData("TvShowTrailer", "TvShow")]
    public void valid_kind_pairs_are_accepted(string attachKind, string targetKind)
    {
        // Arrange
        var request = new global::Api.Dtos.EpisodeAttachRestoreRequest
        {
            AttachKind = attachKind,
            TargetKind = targetKind,
            TargetId = _fixture.CreateGuid(),
            Episode = JsonSerializer.SerializeToElement(new { })
        };

        // Act
        var model = request.ToModel();

        // Assert
        model.Should().NotBeNull();
    }

    [Fact(DisplayName =
        "Restoring a short link overwrites an existing record (an attach's redirect) and creates an absent one, both with the episode's own {podcast}/{id} value, and never reads first like the create-if-absent write (RPP #1876).")]
    public async Task shortner_restore_overwrites_and_creates()
    {
        // Arrange
        _mocker.Use(Options.Create(new ShortnerOptions
        {
            ShortnerUrl = new Uri("https://short.example/"),
            KVShortnerNamespaceId = _fixture.CreateGuid().ToString()
        }));
        var written = new List<KVRecord>();
        _mocker.GetMock<IKVClient>()
            .Setup(c => c.Write(It.IsAny<KVRecord>(), It.IsAny<string>()))
            .Callback<KVRecord, string>((record, _) => written.Add(record))
            .ReturnsAsync(new WriteResult(true));
        var podcast = _fixture.CreatePodcast();
        var episode = _fixture.CreateStoredEpisodeWithYouTubeOnly(podcast);
        var service = _mocker.CreateInstance<ShortnerService>();

        // Act
        var first = await service.Restore(new PodcastEpisode(podcast, episode));
        var second = await service.Restore(new PodcastEpisode(podcast, episode));

        // Assert
        first.Success.Should().BeTrue();
        second.Success.Should().BeTrue();
        written.Should().HaveCount(2);
        written.Should().OnlyContain(r => r.Value == $"{podcast.PodcastNameInSafeUrlForm()}/{episode.Id}");
        _mocker.GetMock<IKVClient>().Verify(
            c => c.ReadWithMetaData(It.IsAny<string>(), It.IsAny<string>()), Times.Never);
    }
}
